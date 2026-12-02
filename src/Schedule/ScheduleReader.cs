using System.Text.Json;
using OotModStudio.Catalog;
using OotModStudio.Mods;
using OotModStudio.Containers;

namespace OotModStudio.Schedule;

/// Reads the NPC schedules of Ocarina of Time (Switch 2, 1.1.1).
///
/// Where they live:
///   Component/AIScheduleParam/&lt;Actor&gt;.game__component__AIScheduleParam.bgyml   loose BYML, one per character,
///       referenced by the actor's ActorParam (Components.AIScheduleRef, "?Component/AIScheduleParam/…").
///   Pack/AIScheduleParam.pack.zs   SARC of quest-step variants ("DoorOfTime_Step01_Npc_Hylia_Impa_Child"), most
///       inheriting a loose file through $parent.
/// A file has a DefaultSchedule and ConditionalSchedule entries (ConditionFlag, IsReverseCondition). Each holds
/// ActionSchedule steps (StartTime hour + StartTime_Minutes, ActionTimeDivision Always/Free/Noon/Night, ActionType
/// ActionN/WanderN/SleepN/GoBackHome, Setting.ArrivalAS/WaitArrivalAS/MovingAS animation sequences, Emotion, …) and
/// EventEntry hooks (OnPlayerTalk, OnNearPlayer, OnActorGathering with TargetActor/TargetAction, ChasePlayer).
/// Places: the scene files (Banc/**/*.bcett.byml.zs) link each placed character to AnchorActionN / AnchorSleep /
/// AnchorGoBackHome actors ("Reference" links); ActionN goes to AnchorActionN.
public static class ScheduleReader
{
    public const string Folder = "Component/AIScheduleParam/";
    public const string Pack = "Pack/AIScheduleParam.pack.zs";
    public const string Suffix = ".game__component__AIScheduleParam.bgyml";

    public static string LoosePath(string name) => Folder + name + Suffix;

    /// The schedule files as one mod has them (its copy of a file when it has one, else the game's), opened once:
    /// files are read through <see cref="ModdedRomfs"/> when first asked for, and a parent document is parsed once
    /// however many variants inherit it.
    public sealed class Source
    {
        readonly Studio _studio;
        readonly Dictionary<string, byte[]?> _loose = new(StringComparer.Ordinal);
        readonly Dictionary<string, Dictionary<string, object?>?> _parsed = new(StringComparer.Ordinal);
        Dictionary<string, byte[]>? _pack;
        bool _packFromMod;

        public string? ModRoot { get; }

        internal Source(Studio studio, string? modRoot)
        {
            _studio = studio;
            ModRoot = string.IsNullOrWhiteSpace(modRoot) ? null : Path.GetFullPath(modRoot);
        }

        byte[]? Loose(string path)
        {
            if (_loose.TryGetValue(path, out var known)) return known;
            return _loose[path] = ModdedRomfs.Read(_studio, path, ModRoot)?.Plain;
        }

        /// The members of the quest-step pack (empty when the game has none).
        public Dictionary<string, byte[]> PackMembers
        {
            get
            {
                if (_pack != null) return _pack;
                var f = ModdedRomfs.Read(_studio, Pack, ModRoot);
                _packFromMod = f?.FromMod == true;
                return _pack = f == null ? [] : GameSarc.Read(f.Plain);
            }
        }

        Dictionary<string, object?>? Document(string path)
        {
            if (_parsed.TryGetValue(path, out var known)) return known;
            byte[]? bytes = PackMembers.GetValueOrDefault(path) ?? Loose(path);
            return _parsed[path] = bytes is { Length: > 0 } && BymlDoc.Parse(bytes) is Dictionary<string, object?> d ? d : null;
        }

        Dictionary<string, object?> Resolve(Dictionary<string, object?> doc, int depth)
        {
            if (depth > 8 || doc.GetValueOrDefault("$parent") is not string p || p.Length == 0) return doc;
            // a copy each time: the parsed parent is shared by every variant that inherits it, and a merged
            // document may keep the parent's containers, which edits then change in place
            return Document(Normalize(p)) is { } pd ? Byml.Merge(Resolve(ScheduleEditor.Copy(pd), depth + 1), doc) : doc;
        }

        /// Every schedule: the loose files, then the pack's variants.
        public List<CharacterSchedule> All()
        {
            var van = _studio.Vanilla ?? throw new InvalidOperationException("The game dump is needed (Settings: game .nup or romfs).");
            var res = new List<CharacterSchedule>();
            foreach (var path in van.Paths.Where(p => p.StartsWith(Folder, StringComparison.Ordinal) && p.EndsWith(Suffix, StringComparison.Ordinal)).OrderBy(p => p, StringComparer.Ordinal))
                if (Loose(path) is { Length: > 0 } bytes) res.Add(Parse(path, null, bytes, ModdedRomfs.Override(ModRoot, path) != null));
            foreach (var (member, bytes) in PackMembers.OrderBy(k => k.Key, StringComparer.Ordinal))
                if (member.EndsWith(Suffix, StringComparison.Ordinal)) res.Add(Parse(Pack, member, bytes, _packFromMod));
            return res;
        }

        /// One schedule file as this mod has it now: the loose file, or a member of the pack. Null when neither the
        /// mod nor the game has it.
        public CharacterSchedule? One(string romfsPath, string? packMember)
        {
            if (packMember != null) return PackMembers.GetValueOrDefault(packMember) is { } m ? Parse(Pack, packMember, m, _packFromMod) : null;
            return Loose(romfsPath) is { Length: > 0 } b ? Parse(romfsPath, null, b, ModdedRomfs.Override(ModRoot, romfsPath) != null) : null;
        }

        CharacterSchedule Parse(string romfs, string? member, byte[] bytes, bool fromMod)
        {
            var own = BymlDoc.Parse(bytes, out var ver) as Dictionary<string, object?> ?? [];
            string name = Path.GetFileName(member ?? romfs);
            name = name.EndsWith(Suffix, StringComparison.Ordinal) ? name[..^Suffix.Length] : name;
            string? parent = own.GetValueOrDefault("$parent") as string;
            var s = new CharacterSchedule
            {
                Name = name, RomfsPath = romfs, PackMember = member, Parent = parent != null ? Normalize(parent) : null,
                Own = own, Merged = Resolve(own, 0), OriginalBytes = bytes, Version = ver, Character = CharacterOf(name),
                ReadFromMod = fromMod ? ModRoot : null,
            };
            Fill(s);
            return s;
        }
    }

    /// Opens the schedule files as a mod has them (null: as the game has them).
    public static Source Open(Studio studio, string? modRoot = null) => new(studio, modRoot);

    /// Every schedule: the loose files, then the pack's variants. Files a mod overrides are read from the mod when
    /// <paramref name="modRoot"/> is given.
    public static List<CharacterSchedule> ReadAll(Studio studio, string? modRoot = null) => Open(studio, modRoot).All();

    /// "Work/Component/AIScheduleParam/X.game__component__AIScheduleParam.gyml" -> "Component/AIScheduleParam/X…bgyml".
    public static string Normalize(string r) => ActorPacks.Normalize(r);

    /// Builds the tables from the merged document.
    public static void Fill(CharacterSchedule s)
    {
        s.Tables.Clear();
        if (s.Merged.GetValueOrDefault("DefaultSchedule") is Dictionary<string, object?> d) s.Tables.Add(Table(d, -1));
        if (s.Merged.GetValueOrDefault("ConditionalSchedule") is List<object?> list)
            for (int i = 0; i < list.Count; i++) if (list[i] is Dictionary<string, object?> c) s.Tables.Add(Table(c, i));
    }

    static ScheduleTable Table(Dictionary<string, object?> raw, int index)
    {
        var t = new ScheduleTable { Raw = raw, Index = index };
        if (raw.GetValueOrDefault("ActionSchedule") is List<object?> steps)
            for (int i = 0; i < steps.Count; i++) if (steps[i] is Dictionary<string, object?> e) t.Entries.Add(new ScheduleEntry { Raw = e, Index = i });
        if (raw.GetValueOrDefault("EventEntry") is List<object?> evs)
            foreach (var ev in evs)
                if (ev is Dictionary<string, object?> e)
                {
                    var actors = (e.GetValueOrDefault("TargetActor") as List<object?>)?.OfType<string>().Select(EventHook.ActorOf).ToList() ?? [];
                    var acts = (e.GetValueOrDefault("TargetAction") as List<object?>)?.Select(x => x is uint u ? u : 0u).ToList() ?? [];
                    t.Events.Add(new EventHook(e.GetValueOrDefault("$type") as string ?? "", e.GetValueOrDefault("EventName") as string ?? e.GetValueOrDefault("ChaseEventName") as string,
                        e.GetValueOrDefault("NearEventName") as string, e.GetValueOrDefault("TalkEventName") as string, actors, acts));
                }
        return t;
    }

    static readonly string[] ActorPrefixes = ["Npc_", "Animal_", "Diary_", "Enemy_", "Obj_", "GossipStone", "HrlField_", "Horse"];

    static string CharacterOf(string name)
    {
        int best = -1;
        foreach (var p in ActorPrefixes)
        {
            int i = name.IndexOf(p, StringComparison.Ordinal);
            if (i > 0 && (best < 0 || i < best)) best = i;
        }
        return best > 0 ? name[best..] : name;
    }

    // ------------------------------------------------------------------ places (scene placements and anchors)

    /// <paramref name="Characters"/>: every character the scan looked for (those with no placement are in it too,
    /// so they are not scanned for again).
    sealed record PlaceCache(string Key, List<string>? Characters, Dictionary<string, List<Placement>> Places);

    /// Placements of the given characters in the scene files, with their anchors. Scanning the scenes takes a few
    /// seconds; the result is cached (by default in %LOCALAPPDATA%\OotModStudio\schedule_places.json) together
    /// with the characters it was scanned for: asking for a character the cache doesn't cover scans again, for
    /// everyone asked for so far. <paramref name="cacheFile"/>: another cache file; <paramref name="save"/> false
    /// leaves the file as it is.
    public static Dictionary<string, List<Placement>> Places(Studio studio, IEnumerable<string> characters, IProgress<string>? progress = null, string? cacheFile = null, bool save = true)
    {
        var van = studio.Vanilla ?? throw new InvalidOperationException("The game dump is needed.");
        var banc = van.Paths.Where(p => p.StartsWith("Banc/", StringComparison.Ordinal) && p.EndsWith(".bcett.byml.zs", StringComparison.Ordinal)).OrderBy(p => p, StringComparer.Ordinal).ToList();
        string key = $"v2|{van.Description}|{van.Count}|{banc.Count}";
        bool own = cacheFile != null;
        cacheFile ??= ScheduleFiles.PlacesCache;
        var asked = new HashSet<string>(characters, StringComparer.Ordinal);
        if (asked.Count == 0) return [];   // asked before any schedule was read: nothing to scan, and nothing worth caching
        var want = new HashSet<string>(asked, StringComparer.Ordinal);
        try
        {
            if (File.Exists(cacheFile) && JsonSerializer.Deserialize<PlaceCache>(File.ReadAllText(cacheFile)) is { Characters: { } had } c && c.Key == key)
            {
                if (asked.IsSubsetOf(had)) return c.Places.Where(kv => asked.Contains(kv.Key)).ToDictionary(kv => kv.Key, kv => kv.Value, StringComparer.Ordinal);
                want.UnionWith(had);   // one scan for everyone asked for so far
            }
        }
        catch { }
        var res = new Dictionary<string, List<Placement>>(StringComparer.Ordinal);
        var lockObj = new object();
        int done = 0;
        Parallel.ForEach(banc, new ParallelOptions { MaxDegreeOfParallelism = Math.Max(1, Environment.ProcessorCount / 2) }, p =>
        {
            try
            {
                var plain = studio.Game.Decompress(van.Read(p)!, p);
                if (BymlDoc.Parse(plain) is not Dictionary<string, object?> doc || doc.GetValueOrDefault("Actors") is not List<object?> actors) return;
                var byHash = new Dictionary<ulong, Dictionary<string, object?>>();
                foreach (var a in actors.OfType<Dictionary<string, object?>>()) if (a.GetValueOrDefault("Hash") is ulong h) byHash[h] = a;
                string scene = p["Banc/".Length..^".bcett.byml.zs".Length];
                foreach (var a in actors.OfType<Dictionary<string, object?>>())
                {
                    if (a.GetValueOrDefault("Gyaml") is not string g || !want.Contains(g)) continue;
                    var anchors = new List<Anchor>();
                    if (a.GetValueOrDefault("Links") is List<object?> links)
                        foreach (var l in links.OfType<Dictionary<string, object?>>())
                            if (l.GetValueOrDefault("Dst") is ulong dst && byHash.TryGetValue(dst, out var t) && t.GetValueOrDefault("Gyaml") is string tg && tg.StartsWith("Anchor", StringComparison.Ordinal))
                            {
                                var v = Vec(t.GetValueOrDefault("Translate")); var r = Vec(t.GetValueOrDefault("Rotate"));
                                anchors.Add(new Anchor(tg, v[0], v[1], v[2], r[1]));
                            }
                    var pos = Vec(a.GetValueOrDefault("Translate"));
                    float radius = Byml.Float(a.GetValueOrDefault("MoveRadius")) ?? 0;
                    lock (lockObj)
                    {
                        if (!res.TryGetValue(g, out var list)) res[g] = list = [];
                        list.Add(new Placement(scene, pos[0], pos[1], pos[2], radius, anchors.OrderBy(x => x.Name, StringComparer.Ordinal).ToList()));
                    }
                }
            }
            catch { }
            int n = Interlocked.Increment(ref done);
            if (n % 25 == 0) progress?.Report($"scenes: {n}/{banc.Count}");
        });
        foreach (var l in res.Values) l.Sort((x, y) => string.CompareOrdinal(x.Scene, y.Scene));
        // the user's own cache is left alone when the user's files are off limits (tests, offscreen pictures)
        if (save && (own || !ScheduleFiles.KeepOut))
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(cacheFile)!);
                File.WriteAllText(cacheFile, JsonSerializer.Serialize(new PlaceCache(key, want.OrderBy(x => x, StringComparer.Ordinal).ToList(), res)));
            }
            catch { }
        return res.Where(kv => asked.Contains(kv.Key)).ToDictionary(kv => kv.Key, kv => kv.Value, StringComparer.Ordinal);
    }

    static float[] Vec(object? o) => o is List<object?> l && l.Count >= 3 ? [Byml.Float(l[0]) ?? 0, Byml.Float(l[1]) ?? 0, Byml.Float(l[2]) ?? 0] : [0, 0, 0];

    /// Attaches the scene placements to each schedule (by its character).
    public static void AttachPlaces(Studio studio, IReadOnlyList<CharacterSchedule> all, IProgress<string>? progress = null, string? cacheFile = null, bool save = true)
    {
        var places = Places(studio, all.Select(s => s.Character).Distinct(), progress, cacheFile, save);
        foreach (var s in all)
        {
            s.Placements.Clear();
            if (places.TryGetValue(s.Character, out var l)) s.Placements.AddRange(l);
        }
    }
}
