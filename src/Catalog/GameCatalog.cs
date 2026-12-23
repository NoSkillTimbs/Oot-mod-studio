using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Serialization;
using OotModStudio.Models;
using OotModStudio.Workspace;

namespace OotModStudio.Catalog;

/// Index of every character, item, weapon and armour model, every animation archive and clip, and how equipment
/// attaches to Link. Built once from the game data (parallel, ~1,400 animation archives + ~2,800 models) and cached
/// as JSON under %APPDATA%\OotModStudio\catalog_&lt;hash&gt;.json.
public sealed class GameCatalog
{
    public const int SchemaVersion = 6;   // 3: child-era characters are "Young …"; 4: every character's actors (Npc_, Dm_ …), not only gear's; 5: NPC gear with the items; 6: the shared name rules (Text/NameRules)

    public int Schema { get; set; } = SchemaVersion;
    public string SourceKey { get; set; } = "";
    public string SourceDescription { get; set; } = "";
    public DateTime BuiltUtc { get; set; }
    public double BuildSeconds { get; set; }
    /// String table for bone/material names (entries and bone sets hold indices into it).
    public List<string> Names { get; set; } = [];
    /// Distinct ordered bone-name lists (indices into <see cref="Names"/>), shared by clips and archives.
    public List<int[]> BoneSets { get; set; } = [];
    public List<CatalogEntry> Entries { get; set; } = [];
    public List<AnimArchive> Archives { get; set; } = [];
    /// The actors of the catalog's models (characters' Npc_/Dm_/Enemy_ … actors and the gear's Weapon_/Armor_/Item_/Player_
    /// actors), read from their packs through <see cref="ActorIndex"/>. Look actors up through <see cref="ActorIndex"/>.
    public List<ActorInfo> Actors { get; set; } = [];
    public List<EquipmentBinding> Bindings { get; set; } = [];
    /// Every mask model (Armor_Child_Mask_*, incl. _Shop/_NPC variants) and the head bone it follows.
    public List<MaskFit> Masks { get; set; } = [];
    /// Facts collected while building (mesh-codec variants, unresolved names, errors).
    public List<string> Notes { get; set; } = [];

    /// The Items list's group for what NPCs hold or wear (Dampé's shovel, the soldiers' spears, Sheik's kunai …).
    public const string NpcGearCategory = "NPC gear";

    /// Model categories scanned for the catalog (Land_/Obj_ scenery is skipped).
    public static readonly string[] Categories = ["Player", "Npc", "Enemy", "Animal", "Horse", "Item", "Weapon", "Armor"];

    // ------------------------------------------------------------------ lookups (rebuilt after load)

    Dictionary<string, CatalogEntry> _byId = new(StringComparer.OrdinalIgnoreCase);
    Dictionary<string, AnimArchive> _archives = new(StringComparer.OrdinalIgnoreCase);
    ActorIndex _actorIndex = ActorIndex.Empty;

    /// The catalog's actors indexed both ways (actor -> model, model -> actors); the same module the rest of the app
    /// uses for the game dump (<see cref="Catalog.ActorIndex.For"/>).
    [JsonIgnore] public ActorIndex ActorIndex => _actorIndex;

    void Index()
    {
        _byId = new(StringComparer.OrdinalIgnoreCase);
        foreach (var e in Entries) _byId.TryAdd(e.Id, e);
        foreach (var e in Entries) _byId.TryAdd(e.Archive + "." + e.ModelName, e);
        _archives = Archives.GroupBy(a => a.Name, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
        _actorIndex = ActorIndex.From(Actors);
    }

    public CatalogEntry? Get(string id) => _byId.GetValueOrDefault(id);
    public AnimArchive? Archive(string name) => _archives.GetValueOrDefault(name);
    public ActorInfo? Actor(string name) => _actorIndex.Actor(name);

    public IReadOnlyList<string> BoneNames(CatalogEntry e) => e.BoneNameIds.Select(i => Names[i]).ToArray();

    /// Archives for a model: name-linked ones first, then skeleton-compatible ones.
    public IEnumerable<AnimArchive> ArchivesFor(CatalogEntry e, bool includeCompatible = true)
    {
        foreach (var n in e.LinkedArchives) if (Archive(n) is { } a) yield return a;
        if (includeCompatible) foreach (var n in e.CompatibleArchives) if (Archive(n) is { } a) yield return a;
    }

    public IEnumerable<EquipmentBinding> BindingsFor(string equipmentIdOrActor, string? user = null) =>
        Bindings.Where(b => (string.Equals(b.EquipmentActor, equipmentIdOrActor, StringComparison.OrdinalIgnoreCase)
                             || string.Equals(b.EquipmentId, equipmentIdOrActor, StringComparison.OrdinalIgnoreCase))
                            && (user == null || string.Equals(b.User, user, StringComparison.OrdinalIgnoreCase)));

    // ------------------------------------------------------------------ search

    static string[] Tokens(string? text) => (text ?? "").Split([' ', '\t', ','], StringSplitOptions.RemoveEmptyEntries);

    /// Entries whose id, display name, category, slot or kind contain every word of <paramref name="text"/> (case-insensitive).
    public IEnumerable<CatalogEntry> Search(string text, CatalogKind? kind = null)
    {
        var tokens = Tokens(text);
        string whole = text?.Trim() ?? "";
        return Entries
            .Where(e => kind == null || e.Kind == kind)
            .Select(e =>
            {
                string hay = $"{e.Id} {e.DisplayName} {e.Category} {e.Kind} {(e.Slot == EquipmentSlot.None ? "" : e.Slot)} {e.Archive}";
                if (!tokens.All(t => hay.Contains(t, StringComparison.OrdinalIgnoreCase))) return (e, -1);
                int score = whole.Length == 0 ? 3
                    : e.Id.Equals(whole, StringComparison.OrdinalIgnoreCase) || e.DisplayName.Equals(whole, StringComparison.OrdinalIgnoreCase) ? 0
                    : e.DisplayName.StartsWith(whole, StringComparison.OrdinalIgnoreCase) || e.Id.StartsWith(whole, StringComparison.OrdinalIgnoreCase) ? 1
                    : e.DisplayName.Contains(whole, StringComparison.OrdinalIgnoreCase) ? 2 : 3;
                return (e, score);
            })
            .Where(x => x.Item2 >= 0)
            .OrderBy(x => x.Item2).ThenBy(x => x.e.Kind).ThenBy(x => x.e.DisplayName, StringComparer.OrdinalIgnoreCase)
            .Select(x => x.e);
    }

    // ------------------------------------------------------------------ cache

    static readonly JsonSerializerOptions Json = new()
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Converters = { new JsonStringEnumConverter() },
    };

    public static string DefaultCacheDir => AppPaths.Roaming;

    public static string CachePath(CatalogSource src, string? cacheDir = null) => Path.Combine(cacheDir ?? CacheDirForTests ?? DefaultCacheDir, $"catalog_{src.KeyHash}.json");

    /// A test run's own folder for the kept catalogs (the tests' module initializer sets it; null: <see cref="DefaultCacheDir"/>),
    /// so a test run never writes catalog_*.json into the user's profile.
    internal static string? CacheDirForTests;

    public void Save(string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        string tmp = path + ".tmp";
        using (var fs = File.Create(tmp)) JsonSerializer.Serialize(fs, this, Json);
        File.Move(tmp, path, overwrite: true);
    }

    public static GameCatalog? TryLoad(string path, string? expectedKey = null)
    {
        try
        {
            if (!File.Exists(path)) return null;
            using var fs = File.OpenRead(path);
            var c = JsonSerializer.Deserialize<GameCatalog>(fs, Json);
            if (c == null || c.Schema != SchemaVersion || (expectedKey != null && c.SourceKey != expectedKey)) return null;
            c.Index();
            return c;
        }
        catch { return null; }
    }

    /// Loads the cached catalog for this source, or builds (and caches) it.
    public static GameCatalog LoadOrBuild(CatalogSource src, IProgress<(int done, int total, string item)>? progress = null, CancellationToken ct = default, string? cacheDir = null)
    {
        string path = CachePath(src, cacheDir);
        if (TryLoad(path, src.CacheKey) is { } cached) { MarkUsed(path); PruneCaches(path); return cached; }
        var built = Build(src, progress, ct);
        // a catalog built without the means to read the game (no dictionary, no string table, unreadable files) is
        // used this once and built again next time, never kept
        if (built.Incomplete is { } why) built.Notes.Add($"Cache not written: {why}");
        else try { built.Save(path); PruneCaches(path); } catch (Exception ex) { built.Notes.Add($"Cache not written: {ex.Message}"); }
        return built;
    }

    /// How many catalog caches are kept: the one in use and the last other one (two dumps used in turn don't rebuild).
    public const int CachesKept = 2;

    static void MarkUsed(string path)
    {
        try { File.SetLastWriteTimeUtc(path, DateTime.UtcNow); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    /// Deletes catalog caches of other dumps (and versions) beyond the <see cref="CachesKept"/> used last, and
    /// leftover ".tmp" files: %APPDATA%\OotModStudio held six (41 MB), five of them stale.
    public static void PruneCaches(string inUse)
    {
        try
        {
            var dir = new DirectoryInfo(Path.GetDirectoryName(inUse)!);
            if (!dir.Exists) return;
            var others = dir.GetFiles("catalog_*.json").Where(f => !f.FullName.Equals(Path.GetFullPath(inUse), StringComparison.OrdinalIgnoreCase))
                .OrderByDescending(f => f.LastWriteTimeUtc).Skip(CachesKept - 1);
            foreach (var f in others.Concat(dir.GetFiles("catalog_*.json.tmp").Where(t => t.LastWriteTimeUtc < DateTime.UtcNow.AddHours(-1))))
                try { f.Delete(); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    /// Why a catalog just built is not fit to keep (it could not read most of the game), or null. Not saved.
    [JsonIgnore] public string? Incomplete { get; private set; }

    const string MeshCodec = "not a BFRES (mesh-codec?)";

    static string? IncompleteBecause(GameCatalog cat, bool strings, ActorIndex actors)
    {
        if (!strings) return "no external string table (Shader/ExternalBinaryString.bfres.zs)";
        if (cat.Entries.Count == 0) return "no models found";
        // kept for good, so one unread file would leave its character out until the dump changes
        int broken = cat.Entries.Count(e => e.Error is not (null or MeshCodec)) + cat.Archives.Count(a => a.Error is not (null or MeshCodec));
        if (broken > 0) return $"{broken} of {cat.Entries.Count + cat.Archives.Count} models and animation sets couldn't be read";
        if (actors.Failures.Count > 0) return $"{actors.Failures.Count} of {actors.Packs} actor packs couldn't be read";
        return null;
    }

    // ------------------------------------------------------------------ build

    sealed record Scan(ModelEntry Entry, ScannedBfres? Bfres, string? Error);

    public static GameCatalog Build(CatalogSource src, IProgress<(int done, int total, string item)>? progress = null, CancellationToken ct = default)
    {
        var sw = Stopwatch.StartNew();
        var cat = new GameCatalog { SourceKey = src.CacheKey, SourceDescription = src.Description, BuiltUtc = DateTime.UtcNow };

        byte[]? zsPack = Containers.ZsDictionaries.Choose(src.ReadRomfs(Containers.ZsDictionaries.RomfsPath), src.ZsDicPackPath);
        if (zsPack == null) cat.Notes.Add("No ZsDic.pack.zs found: only dictionary-less zstd files can be read.");
        using var dec = new Containers.GameZstd(zsPack);

        var ext = ExternalStringTable.Empty;
        if (src.ReadRomfs("Shader/ExternalBinaryString.bfres.zs") is { } es) ext = ExternalStringTable.Parse(dec.Decompress(es));
        else cat.Notes.Add("Shader/ExternalBinaryString.bfres.zs not found: names in OoT models cannot be resolved.");

        // ---- pick files
        var all = src.Models.Entries.Where(e => e.RomfsPath.StartsWith("Model/", StringComparison.Ordinal) && e.FileName.Contains(".bfres", StringComparison.OrdinalIgnoreCase)).ToList();
        // Characters and gear (ModelEntry.Group); Land_/Obj_ scenery is skipped.
        var modelFiles = all.Where(e => e.Kind == ModelKind.Model && (Categories.Contains(e.Category) || e.Group != ModelGroup.Environment)).ToList();
        var animFiles = all.Where(e => e.Kind == ModelKind.Animation).ToList();
        var skeletonFiles = all.Where(e => e.Kind == ModelKind.Skeleton).ToDictionary(e => e.Actor, e => e.RomfsPath, StringComparer.Ordinal);
        // Scan the .zs of each model (the .mc twin is listed with it; its mesh-codec payload is not a BFRES).
        var groups = modelFiles.GroupBy(e => e.Actor + "." + e.Part, StringComparer.Ordinal).ToList();
        var toScan = groups.Select(g => g.FirstOrDefault(e => e.Codec == "zs") ?? g.First()).Concat(animFiles)
            .OrderBy(e => e.NupFileIndex).ThenBy(e => e.RomfsPath, StringComparer.Ordinal).ToList();

        // ---- actor packs to read
        var packNames = FindActorPacks(src, modelFiles);
        int total = toScan.Count + packNames.Count;
        int done = 0;

        var scans = new Scan[toScan.Count];
        // mostly decoding (the reads go in file order through the dump): the CPU policy, one core left for the window
        var po = Throttle.CpuOptions(ct);
        Parallel.For(0, toScan.Count, po, i =>
        {
            var e = toScan[i];
            try
            {
                var plain = dec.Decompress(e.ReadRaw());
                scans[i] = BfresInfo.IsBfres(plain) ? new Scan(e, BfresScanner.Scan(plain, ext), null) : new Scan(e, null, MeshCodec);
            }
            catch (Exception ex) { scans[i] = new Scan(e, null, ex.Message); }
            progress?.Report((Interlocked.Increment(ref done), total, e.FileName));
        });
        // a file that couldn't be read (a drive away for a moment, too little memory) is read once more, one at a time
        foreach (int i in Enumerable.Range(0, scans.Length).Where(i => scans[i] is { Error: not null and not MeshCodec }))
        {
            ct.ThrowIfCancellationRequested();
            try { scans[i] = new Scan(toScan[i], BfresScanner.Scan(dec.Decompress(toScan[i].ReadRaw()), ext), null); } catch (Exception ex) { scans[i] = new Scan(toScan[i], null, ex.Message); }
        }

        var modelPaths = new HashSet<string>(all.Select(e => e.RomfsPath), StringComparer.Ordinal);
        var actorIndex = ActorIndex.Build(packNames, p => src.ReadRomfs(p) is { } raw ? dec.Decompress(raw) : null, modelPaths.Contains, po,
                                          name => progress?.Report((Interlocked.Increment(ref done), total, name)));
        cat.Notes.AddRange(actorIndex.Failures);
        // kept in the cache: the actors of the catalog's own models, and the gear/player actors (bindings, masks)
        var entryPaths = new HashSet<string>(groups.SelectMany(g => g.Select(e => e.RomfsPath)), StringComparer.Ordinal);
        var actorInfos = actorIndex.Actors.Values.Where(a => IsGearActor(a.Name) || (a.ModelPath != null && entryPaths.Contains(a.ModelPath))).ToList();

        // ---- string/bone-set tables
        var nameIds = new Dictionary<string, int>(StringComparer.Ordinal);
        int Name(string s) { if (!nameIds.TryGetValue(s, out int id)) { id = cat.Names.Count; cat.Names.Add(s); nameIds[s] = id; } return id; }
        var setIds = new Dictionary<string, int>(StringComparer.Ordinal);
        int BoneSet(IEnumerable<string> bones)
        {
            var ids = bones.Select(Name).ToArray();
            if (ids.Length == 0) return -1;
            string key = string.Join(",", ids);
            if (!setIds.TryGetValue(key, out int id)) { id = cat.BoneSets.Count; cat.BoneSets.Add(ids); setIds[key] = id; }
            return id;
        }

        // ---- entries
        var scanByPath = scans.ToDictionary(s => s.Entry.RomfsPath, StringComparer.Ordinal);
        var modelIdCount = groups.GroupBy(g => g.First().Part, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.Count(), StringComparer.Ordinal);
        foreach (var g in groups.OrderBy(g => g.Key, StringComparer.Ordinal))
        {
            var first = g.First();
            var scanned = g.Select(e => scanByPath.GetValueOrDefault(e.RomfsPath)).FirstOrDefault(s => s != null);
            var m = scanned?.Bfres?.Models.FirstOrDefault();
            string modelName = first.Part;
            var e = new CatalogEntry
            {
                Archive = first.Actor,
                ModelName = modelName,
                Id = modelIdCount[modelName] > 1 ? $"{first.Actor}.{modelName}" : modelName,
                Category = CategoryFor(first.Actor, modelName),
                Kind = first.Category switch
                {
                    "Item" => CatalogKind.Item, "Weapon" => CatalogKind.Weapon, "Armor" => CatalogKind.Equipment,
                    _ => first.Group == ModelGroup.Gear ? CatalogKind.Item : CatalogKind.Character,
                },
                ModelPaths = g.Select(x => x.RomfsPath).OrderBy(p => p.EndsWith(".mc", StringComparison.Ordinal) ? 1 : 0).ToList(),
                Error = scanned?.Error,
            };
            e.DisplayName = modelName == first.Actor || modelName.StartsWith(first.Category + "_", StringComparison.Ordinal) || FriendlyNames.IsKnown(modelName)
                ? FriendlyNames.For(modelName)
                : $"{FriendlyNames.For(first.Actor)} ({FriendlyNames.SplitCamel(modelName.Replace('_', ' '))})";
            if (m != null)
            {
                e.Bones = m.Bones.Count;
                e.Shapes = scanned!.Bfres!.Models.Sum(x => x.Shapes);
                e.Materials = scanned.Bfres.Models.Sum(x => x.Materials);
                e.BoneNameIds = m.Bones.Select(Name).ToArray();
                e.MaterialNameIds = scanned.Bfres.Models.SelectMany(x => x.MaterialNames).Select(Name).ToArray();
                e.SkeletonSignature = Fnv(m.Bones);
                e.RootBone = m.Bones.FirstOrDefault();
                int head = m.Bones.IndexOf("Head");
                if (head >= 0) { var t = m.World(head).Translation; e.HeadBindPosition = [MathF.Round(t.X, 5), MathF.Round(t.Y, 5), MathF.Round(t.Z, 5)]; }
            }
            cat.Entries.Add(e);
            if (g.Any(x => x.Codec == "mc"))
                cat.Notes.Add($"Mesh-codec twin: {string.Join(" + ", e.ModelPaths.Select(p => $"{Path.GetFileName(p)} ({g.First(x => x.RomfsPath == p).StoredSize:N0} B)"))}");
        }
        foreach (var e in cat.Entries.Where(e => e.Kind == CatalogKind.Character && e.Bones <= 1)) e.Category += " (static)";

        // ---- animation archives
        foreach (var s in scans.Where(s => s.Entry.Kind == ModelKind.Animation).OrderBy(s => s.Entry.RomfsPath, StringComparer.Ordinal))
        {
            var a = new AnimArchive { Name = s.Entry.Actor, Path = s.Entry.RomfsPath, Error = s.Error };
            if (s.Bfres is { } b)
            {
                var union = new List<string>();
                var seen = new HashSet<string>(StringComparer.Ordinal);
                foreach (var c in b.Clips)
                {
                    a.Clips.Add(new ClipInfo { Name = c.Name, Frames = c.Frames, Loop = c.Loop, Baked = c.Baked, BoneSet = BoneSet(c.Bones) });
                    foreach (var bn in c.Bones) if (seen.Add(bn)) union.Add(bn);
                }
                a.UnionBoneSet = BoneSet(union);
                a.MaterialAnims = b.MaterialAnims.Count; a.VisibilityAnims = b.VisibilityAnims.Count;
                a.ShapeAnims = b.ShapeAnims.Count; a.SceneAnims = b.SceneAnims.Count;
                a.MaterialAnimNames = b.MaterialAnims; a.VisibilityAnimNames = b.VisibilityAnims;
                if (b.UnresolvedStrings > 0) cat.Notes.Add($"{a.Path}: {b.UnresolvedStrings} unresolved names");
            }
            cat.Archives.Add(a);
        }

        cat.Actors = actorInfos.OrderBy(a => a.Name, StringComparer.Ordinal).ToList();
        cat.Index();
        LinkArchives(cat);
        LinkActors(cat);
        cat.Index();
        cat.Incomplete = IncompleteBecause(cat, ext.Count > 0, actorIndex);
        sw.Stop();
        cat.BuildSeconds = sw.Elapsed.TotalSeconds;
        return cat;
    }

    static readonly string[] GearPrefixes = ["Weapon_", "Armor_", "Item_", "Player_"];

    /// The player's and the gear's actors: the only ones that give equipment slots, bindings and masks (an NPC's
    /// own WeaponParam is not a sword Link can hold).
    static bool IsGearActor(string name) => GearPrefixes.Any(x => name.StartsWith(x, StringComparison.Ordinal));

    /// What an NPC holds or wears, listed with the items in <see cref="NpcGearCategory"/>: a model one of the NPC
    /// equipment actors (Npc_Equipment_NNN, which the NPCs' equipment tables name: the soldiers' spears, Dampé's
    /// shovel …) or a cutscene item actor (Dm_Item_*) shows, when it is the NPCs' own model (Npc_Equipment_*) or was
    /// filed as a character (Sheik's kunai lives in Sheik's archive, the Poe lantern under the enemies). Link's models
    /// that NPCs also hold (the Deku Stick and Shield, bottles, ocarinas, masks, Sheik's harp) keep their place.
    static bool IsNpcGear(CatalogEntry e) =>
        e.Actors.Any(a => a.StartsWith("Npc_Equipment_", StringComparison.Ordinal) || a.StartsWith("Dm_Item_", StringComparison.Ordinal))
        && (e.Kind == CatalogKind.Character || e.ModelName.StartsWith("Npc_Equipment_", StringComparison.Ordinal));

    /// Every actor pack of the game. Characters' actors are named differently from their models
    /// (Npc_Kokiri_Saria_Child shows Npc_Kokiri_WC_Saria), so all of them are read; until schema 4 only the gear's
    /// were, and no character knew its actors.
    static List<string> FindActorPacks(CatalogSource src, List<ModelEntry> models)
    {
        if (src.RomfsPaths != null) return ActorIndex.PackNames(src.RomfsPaths);
        // No listing: probe names derived from the models plus the player/weapon actors whose names differ from their
        // models (character actors can't be guessed from their model names this way).
        var names = new HashSet<string>(StringComparer.Ordinal) { "Player_Adult", "Player_Child", "Player_Base", "Weapon_Range_Hookshot", "Weapon_Range_Longshot", "Weapon_Hammer", "Weapon_Boomerang", "Weapon_Bottle", "Weapon_DekuStick", "Weapon_FishingRod" };
        foreach (var m in models) { names.Add(m.Actor); names.Add(m.Part); }
        return names.Where(n => src.ReadRomfs(ActorIndex.PackPath(n)) != null).OrderBy(n => n, StringComparer.Ordinal).ToList();
    }

    static string CategoryFor(string archive, string model)
    {
        var t = archive.Split('_');
        switch (t[0])
        {
            case "Enemy" when archive.StartsWith("Enemy_DungeonBoss", StringComparison.Ordinal): return "Boss";
            case "Enemy" when archive.StartsWith("Enemy_MiddleBoss", StringComparison.Ordinal): return "MiniBoss";
            case "Animal" when archive.StartsWith("Animal_Horse", StringComparison.Ordinal): return "Horse";
            case "Horse": return "Horse tack";
            case "Weapon" when t.Length > 1: return t[1] switch { "Range" => model.Contains("SlingShot") ? "Slingshot" : "Bow", "Quiver" => "Quiver", _ => t[1] };
            case "Armor":
                return ActorPacks.SlotFromName(model) switch
                {
                    EquipmentSlot.Mask => "Mask", EquipmentSlot.Head => "Head", EquipmentSlot.Boots => "Boots", EquipmentSlot.Gauntlets => "Gauntlets",
                    EquipmentSlot.Lens => "Lens", EquipmentSlot.Tunic => "Tunic", _ => "Armor",
                };
            case "Npc" when t.Length > 1 && t[1] is "Hylia" or "Kokiri" or "Goron" or "Zora" or "Gerudo": return "Npc " + t[1];
            default: return t[0];
        }
    }

    static string Fnv(IEnumerable<string> names)
    {
        ulong h = 14695981039346656037UL;
        foreach (var n in names)
        {
            foreach (char c in n) { h ^= c; h *= 1099511628211UL; }
            h ^= 0xFF; h *= 1099511628211UL;
        }
        return h.ToString("x16");
    }

    /// Owners by name ("&lt;Archive&gt;_..._Animation", "Dm_&lt;Cut&gt;_&lt;Actor&gt;"), plus skeleton matches by bone-name sets.
    static void LinkArchives(GameCatalog cat)
    {
        // Keys an archive name can refer to: model archive names and model names.
        var byKey = new Dictionary<string, List<CatalogEntry>>(StringComparer.Ordinal);
        foreach (var e in cat.Entries)
            foreach (var k in new[] { e.Archive, e.ModelName }.Distinct())
            {
                if (!byKey.TryGetValue(k, out var l)) byKey[k] = l = [];
                if (!l.Contains(e)) l.Add(e);
            }
        var keys = byKey.Keys.OrderByDescending(k => k.Length).ToList();

        foreach (var a in cat.Archives)
        {
            string n = a.Name;
            string? key = null;
            if (n.StartsWith("Dm_", StringComparison.Ordinal))
            {
                string rest = n[3..];
                key = keys.FirstOrDefault(k => rest.EndsWith("_" + k, StringComparison.Ordinal));
                if (key != null) a.Cutscene = rest[..^(key.Length + 1)];
            }
            else key = keys.FirstOrDefault(k => n == k || n.StartsWith(k + "_", StringComparison.Ordinal));
            if (key != null)
            {
                var owners = byKey[key];
                // Prefer skinned models of the archive over its static parts.
                var skinned = owners.Where(o => o.Skinned).ToList();
                a.Owners = (skinned.Count > 0 ? skinned : owners).Select(o => o.Id).ToList();
            }
        }

        // Skeleton matching.
        var skels = cat.Entries.Where(e => e.Skinned && e.BoneNameIds.Length > 0)
            .GroupBy(e => e.SkeletonSignature).Select(g => (Ids: g.Select(e => e.Id).ToList(), Set: new HashSet<int>(g.First().BoneNameIds))).ToList();
        Parallel.ForEach(cat.Archives, a =>
        {
            if (a.UnionBoneSet < 0) return;
            var u = cat.BoneSets[a.UnionBoneSet];
            if (u.Length < 3) return;
            var scored = new List<(double Score, List<string> Ids)>();
            foreach (var (ids, set) in skels)
            {
                int hit = 0;
                foreach (int b in u) if (set.Contains(b)) hit++;
                if (hit < u.Length * 0.98 || hit < 3) continue;
                double jaccard = hit / (double)(u.Length + set.Count - hit);
                if (jaccard < 0.2) continue;
                scored.Add((jaccard, ids));
            }
            if (scored.Count == 0) return;
            double best = scored.Max(s => s.Score);
            a.Compatible = scored.Where(s => s.Score >= best * 0.5).OrderByDescending(s => s.Score).SelectMany(s => s.Ids).Distinct().Take(24).ToList();
            if (a.Owners.Count == 0) a.Owners = scored.Where(s => s.Score >= best - 1e-9).SelectMany(s => s.Ids).Distinct().ToList();
        });

        foreach (var a in cat.Archives)
        {
            foreach (var o in a.Owners) if (cat.Get(o) is { } e && !e.LinkedArchives.Contains(a.Name)) e.LinkedArchives.Add(a.Name);
            foreach (var o in a.Compatible) if (cat.Get(o) is { } e && !e.LinkedArchives.Contains(a.Name) && !e.CompatibleArchives.Contains(a.Name)) e.CompatibleArchives.Add(a.Name);
        }
    }

    static void LinkActors(GameCatalog cat)
    {
        var byPath = new Dictionary<string, CatalogEntry>(StringComparer.Ordinal);
        foreach (var e in cat.Entries) foreach (var p in e.ModelPaths) byPath[p] = e;
        foreach (var a in cat.Actors)
        {
            if (a.ModelPath == null || !byPath.TryGetValue(a.ModelPath, out var e)) continue;
            if (!e.Actors.Contains(a.Name)) e.Actors.Add(a.Name);
            if (!IsGearActor(a.Name)) continue;   // characters' actors: known by their models, nothing more (as before schema 4)
            var slot = ActorPacks.SlotFor(a);
            // The Weapon_/Armor_ actor is the equipped one; Item_ actors are pickups and only fill gaps.
            if (slot != EquipmentSlot.None && (e.Slot == EquipmentSlot.None || !a.Name.StartsWith("Item_", StringComparison.Ordinal))) e.Slot = slot;
            // Animations named by the actor's AnimationParam.
            foreach (var res in a.AnimationResources)
                foreach (var arc in cat.Archives.Where(x => x.Name == res || x.Name.StartsWith(res + "_", StringComparison.Ordinal)))
                {
                    if (!arc.Owners.Contains(e.Id)) arc.Owners.Add(e.Id);
                    if (!e.LinkedArchives.Contains(arc.Name)) e.LinkedArchives.Add(arc.Name);
                    e.CompatibleArchives.Remove(arc.Name);
                }
        }
        foreach (var e in cat.Entries.Where(e => e.Slot == EquipmentSlot.None && e.Kind is CatalogKind.Weapon or CatalogKind.Equipment))
            e.Slot = ActorPacks.SlotFromName(e.Archive);
        foreach (var e in cat.Entries.Where(IsNpcGear))
        {
            e.Kind = CatalogKind.Item;
            e.Category = NpcGearCategory;
        }

        cat.Bindings = ActorPacks.DeriveBindings(cat.ActorIndex.Actors.Values.Where(a => IsGearActor(a.Name)).ToDictionary(a => a.Name, StringComparer.Ordinal),p => p != null && byPath.TryGetValue(p, out var e) ? e.Id : null);
        foreach (var b in cat.Bindings.Where(b => b.Method == BindMethod.SameBone))
        {
            if (b.EquipmentId == null || cat.Get(b.EquipmentId) is not { } eq || cat.Get(b.User) is not { } user) continue;
            var userBones = new HashSet<int>(user.BoneNameIds);
            var shared = eq.BoneNameIds.Where(userBones.Contains).Select(i => cat.Names[i]).ToList();
            string[] prefer = b.Slot switch
            {
                EquipmentSlot.Mask or EquipmentSlot.Head or EquipmentSlot.Lens => ["Head", "Neck"],
                EquipmentSlot.Boots => ["Ankle_L", "Ankle_R", "Leg_2_L"],
                EquipmentSlot.Gauntlets => ["Wrist_L", "Wrist_R", "Arm_2_L"],
                _ => ["Skl_Root", "Spine_1"],
            };
            b.TargetBone = prefer.FirstOrDefault(shared.Contains)
                ?? shared.FirstOrDefault(n => n is not ("Root" or "Skl_Root") && !n.StartsWith("Ph_", StringComparison.Ordinal)) ?? shared.FirstOrDefault();
            b.Notes = $"{shared.Count}/{eq.Bones} bones of {eq.Id} copy the same-named bone of {user.Id} (anchor: {b.TargetBone}). " + b.Notes;
        }

        // Masks: every Armor_Child_Mask_* model incl. shop/NPC variants (which have no actor of their own).
        static float[]? V(ActorInfo? a, string k)
        {
            if (a == null || !a.Facts.TryGetValue(k, out var s)) return null;
            var p = s.Split(',', StringSplitOptions.TrimEntries);
            return p.Length == 3 && p.All(x => float.TryParse(x, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out _))
                ? p.Select(x => float.Parse(x, System.Globalization.CultureInfo.InvariantCulture)).ToArray() : null;
        }
        foreach (var e in cat.Entries.Where(e => e.Slot == EquipmentSlot.Mask || e.Archive.Contains("_Mask_", StringComparison.Ordinal)).OrderBy(e => e.Id, StringComparer.Ordinal))
        {
            e.Slot = EquipmentSlot.Mask;
            var actor = cat.Actor(e.Archive) ?? e.Actors.Select(cat.Actor).FirstOrDefault(a => a != null && a.Name.StartsWith("Armor_", StringComparison.Ordinal));
            string user = e.Archive.Contains("_Adult_", StringComparison.Ordinal) ? "Player_Adult" : "Player_Child";
            var u = cat.Get(user);
            var bones = e.BoneNameIds.Select(i => cat.Names[i]).ToList();
            string anchor = bones.Contains("Head") ? "Head" : bones.LastOrDefault(b => !b.StartsWith("Ph_", StringComparison.Ordinal)) ?? "Head";
            var mf = new MaskFit
            {
                EquipmentId = e.Id, DisplayName = e.DisplayName, User = user, AnchorBone = anchor, MaskBones = bones, Actor = actor?.Name,
                Variant = e.ModelName.EndsWith("_Shop", StringComparison.Ordinal) ? "Shop" : e.ModelName.EndsWith("_NPC", StringComparison.Ordinal) ? "NPC" : "Worn",
                BindType = actor?.Facts.GetValueOrDefault("SameBoneModelBindParam.BindType") ?? "RotTrans",
                MaskHeadBind = e.HeadBindPosition, UserHeadBind = u?.HeadBindPosition,
                HandIKOffsetChild = V(actor, "MaskParam.HandIKOffsetForChild"), HandIKOffsetAdult = V(actor, "MaskParam.HandIKOffsetForAdult"),
                Source = actor != null ? $"{actor.PackPath}: {actor.Components.GetValueOrDefault("SameBoneModelBindRef")}, {actor.Components.GetValueOrDefault("GameParameter.MaskParam")}"
                                       : $"{e.ModelPaths.FirstOrDefault()} (no actor pack; variant of {e.Archive})",
            };
            if (mf.MaskHeadBind != null && mf.UserHeadBind != null)
                mf.HeadDelta = [.. mf.MaskHeadBind.Zip(mf.UserHeadBind, (a, b) => MathF.Round(a - b, 5))];
            mf.Notes = mf.Variant != "Worn"
                ? "Display/NPC variant: not bound to Link (static or own small rig)."
                : mf.MaskHeadBind is { } mh && mh.All(x => MathF.Abs(x) < 1e-4)
                    ? $"The mask rig is the {user} spine chain (Skl_Root-Spine_1-Spine_2-Neck-{anchor}) lowered so its {anchor} bone sits at the model origin; the mesh is modelled around that pivot. At runtime every mask bone copies {user}'s same-named bone ({mf.BindType}), so the mask follows the user's {anchor} bone. A replacement head keeps the vanilla fit if its {anchor} bone keeps the vanilla pivot ({string.Join(", ", mf.UserHeadBind ?? [])}) and orientation and the face surface stays where Link's was; otherwise offset the mask mesh by the difference relative to {anchor}."
                    : $"Mask authored in {user} model space; delta to the user's {anchor} = ({string.Join(", ", mf.HeadDelta ?? [])}).";
            cat.Masks.Add(mf);
        }
    }
}
