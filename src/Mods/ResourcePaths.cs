using OotModStudio.Catalog;
using OotModStudio.Restbl;
using OotModStudio.Containers;

namespace OotModStudio.Mods;

/// Why the game loads (or doesn't load) a file a mod ships (see <see cref="ResourcePaths.Loads"/>).
public enum LoadReason
{
    /// No game dump to check against: nothing can be said, so nothing is flagged.
    NoGame,
    /// The game has a file at this path: the mod's copy replaces it.
    GameFile,
    /// A new file one of the mod's own packs names (a new model, animation set, skeleton, sequence or cloth file).
    Referenced,
    /// A new texture next to the mod's own models (a model names its textures inside the model, not in a pack).
    OwnTexture,
    /// A plain file the game only loads compressed, as &lt;name&gt;.zs.
    NeedsCompressing,
    /// Nothing loads it.
    NotLoaded,
}

/// The answer for one file of a mod. <see cref="By"/> names the pack (and member) that refers to a
/// <see cref="LoadReason.Referenced"/> file; <see cref="Suggestion"/> is the nearest game path for one not loaded.
public sealed record LoadAnswer(string RomfsPath, LoadReason Reason, string? By = null, string? Suggestion = null)
{
    /// The game loads the file under the name it has.
    public bool Loaded => Reason is LoadReason.NoGame or LoadReason.GameFile or LoadReason.Referenced or LoadReason.OwnTexture;
    /// The name the game loads it under once it is fixed: &lt;name&gt;.zs for a file that needs compressing.
    public string LoadedAs => Reason == LoadReason.NeedsCompressing ? RomfsPath + ".zs" : RomfsPath;
}

/// One module answers "does the game load this file, and under which path?".
///
/// Path conventions (static): a pack names files by Work references ("?AS/X.root.asb", "Work/Phive/Cloth/X.phcl",
/// "Work/Component/X.gyml"), its documents name models by ModelProjectName + FmdbName, animation sets by
/// ModelProjectName (+ RetargetModel). Each of those turns into romfs paths here, and nowhere else.
///
/// A mod's romfs on top of the game's (an instance, <see cref="ForMod"/>): the files its own packs refer to (with
/// who refers to them), and whether the game loads each file it ships.
public sealed class ResourcePaths
{
    // ------------------------------------------------------------------ path conventions

    /// The cloth file the game loads for a Work/Phive/Cloth reference (.phcl and .hkt alike).
    public const string ClothSuffix = ".Nin_Ounce_NVN2.bphcl";

    /// A pack's reference to one of its own members -> the member: "?Work/Component/X.gyml" -> "Component/X.bgyml".
    public static string Member(string reference)
    {
        string r = reference.TrimStart('?');
        if (r.StartsWith("Work/", StringComparison.Ordinal)) r = r[5..];
        if (r.EndsWith(".gyml", StringComparison.Ordinal) && !r.EndsWith(".bgyml", StringComparison.Ordinal)) r = r[..^5] + ".bgyml";
        return r;
    }

    /// A member as other members name it through Work/: "Phive/ClothParam/X.phive__ClothParam.bgyml" ->
    /// "Work/Phive/ClothParam/X.phive__ClothParam.gyml" (the inverse of <see cref="Member"/>).
    public static string WorkRef(string member) =>
        "Work/" + (member.EndsWith(".bgyml", StringComparison.Ordinal) ? member[..^".bgyml".Length] + ".gyml" : member);

    /// A member as an ActorParam's Components name it: "?Component/ModelInfo/X.engine__component__ModelInfo.bgyml".
    public static string PackRef(string member) => "?" + member;

    /// The romfs files one path-like value in a pack document names (empty for anything that isn't a path):
    ///  * "?AS/X.root.asb" -> AS/X.root.asb, AS/X.root.asb.zs and AnimationEvent/AsNode/X.root.baev.zs;
    ///  * cloth ("Work/Phive/Cloth/X.phcl" or ".hkt") -> Phive/Cloth/X.Nin_Ounce_NVN2.bphcl, the file the game loads
    ///    for both (plus the literal names);
    ///  * an event flow ("Work/Event/EventFlow/X.evfc", as the RSDB EventSetting rows name it) ->
    ///    Event/EventFlow/X.bfevfl.zs;
    ///  * anything else with a folder and an extension -> that path, with and without .zs.
    public static IEnumerable<string> RomfsFor(string reference)
    {
        if (!reference.Contains('/') || !reference.Contains('.')) yield break;
        string p = reference.TrimStart('?');
        if (p.StartsWith("Work/", StringComparison.Ordinal)) p = p[5..];
        if (EventFlowName(reference) is { } flow) yield return EventFlow(flow);
        if (p.EndsWith(".root.asb", StringComparison.Ordinal))
            yield return SequenceEvents(Path.GetFileName(p)[..^".root.asb".Length]);
        if (ClothName(reference) is { } cloth) yield return Cloth(cloth);
        yield return p;
        yield return p + ".zs";
    }

    public static string ActorPack(string actor) => $"Pack/Actor/{actor}.pack.zs";
    public static string ActorParamMember(string actor) => $"Actor/{actor}.engine__actor__ActorParam.bgyml";

    /// A model: ModelInfo's ModelProjectName + FmdbName (or an animation set's ModelProjectName + RetargetModel).
    public static string Model(string project, string fmdb) => $"Model/{project}.{fmdb}.bfres.zs";
    /// The mesh-cache file the game keeps beside some models.
    public static string ModelMesh(string project, string fmdb) => $"Model/{project}.{fmdb}.bfres.mc";
    /// An animation set's archive (AnimationParam ModelProjectName).
    public static string AnimArchive(string project) => $"Model/{project}.anim.bfres.zs";
    /// An animation set's events.
    public static string AnimEvents(string project) => $"AnimationEvent/Animation/{project}.anim.baev.zs";
    /// The skeleton a retargeted animation set plays through (RetargetModel "Skeleton").
    public static string Skeleton(string project) => Model(project, "Skeleton");

    /// A sequence file (ASRef "?AS/&lt;stem&gt;.root.asb").
    public static string Sequence(string stem) => $"AS/{stem}.root.asb.zs";
    public static string SequenceEvents(string stem) => $"AnimationEvent/AsNode/{stem}.root.baev.zs";
    public static string SequenceRef(string stem) => $"?AS/{stem}.root.asb";
    /// "?AS/Player_Pouch.root.asb" -> "Player_Pouch"; null when the reference isn't a sequence file.
    public static string? SequenceStem(string reference)
    {
        string m = Member(reference);
        return m.StartsWith("AS/", StringComparison.Ordinal) && m.EndsWith(".root.asb", StringComparison.Ordinal) ? m[3..^".root.asb".Length] : null;
    }

    public static string Texture(string name) => $"Tex/{name}.bntx.zs";

    /// The cloth file the game loads: "Phive/Cloth/&lt;name&gt;.Nin_Ounce_NVN2.bphcl".
    public static string Cloth(string name) => $"Phive/Cloth/{name}{ClothSuffix}";
    /// A ControllerSet's ClothList Path ("Work/Phive/Cloth/&lt;name&gt;.phcl"), or a ClothParam's HktPath (extension ".hkt").
    public static string ClothRef(string name, string extension = ".phcl") => $"Work/Phive/Cloth/{name}{extension}";
    /// "Work/Phive/Cloth/X.phcl" or ".hkt" (with or without Work/) -> "X"; null for anything else.
    public static string? ClothName(string reference)
    {
        string r = reference.TrimStart('?');
        if (r.StartsWith("Work/", StringComparison.Ordinal)) r = r[5..];
        const string folder = "Phive/Cloth/";
        if (!r.StartsWith(folder, StringComparison.Ordinal)) return null;
        if (r.EndsWith(".phcl", StringComparison.Ordinal) || r.EndsWith(".hkt", StringComparison.Ordinal)) return r[folder.Length..r.LastIndexOf('.')];
        return null;
    }
    public static string ClothParamMember(string name) => $"Phive/ClothParam/{name}.phive__ClothParam.bgyml";

    /// An event flow file: "Event/EventFlow/&lt;name&gt;.bfevfl.zs".
    public static string EventFlow(string name) => $"Event/EventFlow/{name}.bfevfl.zs";
    /// "Work/Event/EventFlow/X.evfc" (an EventSetting row's FlowchartFileName) -> "X"; null for anything else.
    public static string? EventFlowName(string reference)
    {
        string r = reference.TrimStart('?');
        if (r.StartsWith("Work/", StringComparison.Ordinal)) r = r[5..];
        const string folder = "Event/EventFlow/";
        return r.StartsWith(folder, StringComparison.Ordinal) && r.EndsWith(".evfc", StringComparison.Ordinal) ? r[folder.Length..^".evfc".Length] : null;
    }

    // ------------------------------------------------------------------ what packs refer to

    /// Every romfs file the given packs refer to, with the pack (and member) that does, first naming wins:
    ///  * ModelInfo FmdbName + ModelProjectName -> the model (and its .bfres.mc);
    ///  * AnimationParam entries -> the archive, its events, and the retarget skeleton when IsRetarget;
    ///  * every path-like string value -> <see cref="RomfsFor"/>.
    /// <paramref name="packs"/>: (romfs path of the pack, its members unpacked).
    public static Dictionary<string, string> Referenced(IEnumerable<(string PackPath, IReadOnlyDictionary<string, byte[]> Members)> packs)
    {
        var res = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (packPath, members) in packs)
        {
            string pack = Path.GetFileName(packPath);
            if (pack.EndsWith(".pack.zs", StringComparison.OrdinalIgnoreCase)) pack = pack[..^".pack.zs".Length];
            foreach (var (name, data) in members)
            {
                if (!Containers.GameByml.IsByml(data)) continue;
                object? doc;
                try { doc = Containers.GameByml.ParsePlain(data); } catch { continue; }
                string by = $"{pack} ({Path.GetFileName(name).Split('.')[0]} {ActorPacks.ComponentType(name)})";
                void Add(string path) => res.TryAdd(path, by);
                void Walk(object? o)
                {
                    switch (o)
                    {
                        case Dictionary<string, object?> d:
                        {
                            if (d.GetValueOrDefault("ModelProjectName") is string { Length: > 0 } project)
                            {
                                if (d.GetValueOrDefault("FmdbName") is string { Length: > 0 } fmdb) { Add(Model(project, fmdb)); Add(ModelMesh(project, fmdb)); }
                                else
                                {
                                    Add(AnimArchive(project));
                                    Add(AnimEvents(project));
                                    if (d.GetValueOrDefault("IsRetarget") is true && d.GetValueOrDefault("RetargetModel") is string { Length: > 0 } rm) Add(Model(project, rm));
                                }
                            }
                            foreach (var x in d.Values) Walk(x);
                            break;
                        }
                        case List<object?> l: foreach (var x in l) Walk(x); break;
                        case string s: foreach (var p in RomfsFor(s)) Add(p); break;
                    }
                }
                Walk(doc);
            }
        }
        return res;
    }

    // ------------------------------------------------------------------ a mod's romfs on the game's

    readonly VanillaStore? _game;
    readonly Func<string, byte[]?> _readPlain;
    readonly List<string> _files;
    readonly bool _hasModels;
    Dictionary<string, string>? _referenced;
    /// Where the mod's files are, and the game data that unpacks them: what <see cref="Referenced()"/> is kept under.
    string? _romfsDir;
    long _dataId;

    ResourcePaths(VanillaStore? game, IEnumerable<string> files, Func<string, byte[]?> readPlain)
    {
        _game = game;
        _files = files.ToList();
        _readPlain = readPlain;
        _hasModels = _files.Any(f => f.StartsWith("Model/", StringComparison.OrdinalIgnoreCase));
    }

    /// A mod's romfs folder holding <paramref name="files"/> (romfs-relative, '/' separated), over the game's files.
    /// <paramref name="data"/> unpacks the mod's packs; without it (no RESTBL data) packed packs can't be read and
    /// no file counts as referenced.
    public static ResourcePaths ForMod(GameData? data, VanillaStore? game, string romfsDir, IEnumerable<string> files) =>
        new(game, files, rel =>
        {
            var raw = File.ReadAllBytes(Path.Combine(romfsDir, rel.Replace('/', Path.DirectorySeparatorChar)));
            if (!GameData.IsZstd(raw)) return raw;
            return data?.Decompress(raw, rel);
        }) { _romfsDir = romfsDir, _dataId = InstallCache.IdOf(data) };

    /// What a mod's packs, tables and banks name, kept while those files stay as they are (the install check plans
    /// again and again; reading every pack each time was a third of a second for one big mod): key = folder,
    /// game data, and each input file's size and time.
    static readonly Dictionary<string, Dictionary<string, string>> ReferencedCache = new(StringComparer.OrdinalIgnoreCase);

    static bool IsReferenceSource(string f) =>
        (f.StartsWith("Pack/", StringComparison.OrdinalIgnoreCase) && f.EndsWith(".pack.zs", StringComparison.OrdinalIgnoreCase)) ||
        (f.StartsWith("RSDB/", StringComparison.OrdinalIgnoreCase) && f.EndsWith(".byml.zs", StringComparison.OrdinalIgnoreCase)) ||
        (f.StartsWith("Sound/Resource/", StringComparison.OrdinalIgnoreCase) && f.EndsWith(".bars.zs", StringComparison.OrdinalIgnoreCase));

    string? CacheKey()
    {
        if (_romfsDir == null) return null;
        var sb = new System.Text.StringBuilder(_romfsDir).Append('|').Append(_dataId).Append('|').Append(InstallCache.IdOf(_game));
        foreach (var rel in _files.Where(IsReferenceSource))
        {
            var fi = new FileInfo(Path.Combine(_romfsDir, rel.Replace('/', Path.DirectorySeparatorChar)));
            if (!fi.Exists) return null;
            sb.Append('|').Append(rel).Append('*').Append(fi.Length).Append('*').Append(fi.LastWriteTimeUtc.Ticks);
        }
        return sb.ToString();
    }

    /// Files the mod's own actor packs (Pack/**.pack.zs), its own RSDB tables (an EventSetting row naming a new event
    /// flow, an ActorInfo row naming a new actor) and its own sound banks (a streamed cue) refer to, with who refers to
    /// them (worked out once, and kept while those files stay as they are).
    public IReadOnlyDictionary<string, string> Referenced()
    {
        if (_referenced != null) return _referenced;
        string? key = CacheKey();
        lock (ReferencedCache) if (key != null && ReferencedCache.TryGetValue(key, out var known)) return _referenced = known;
        var res = Read(out bool whole);
        if (key != null && whole)   // a file that couldn't be read now may name something: looked at again next time
            lock (ReferencedCache)
            {
                if (ReferencedCache.Count >= 64) ReferencedCache.Clear();   // another library's mods: a few kB each
                ReferencedCache[key] = res;
            }
        return _referenced = res;
    }

    Dictionary<string, string> Read(out bool whole)
    {
        whole = true;
        var packs = new List<(string, IReadOnlyDictionary<string, byte[]>)>();
        foreach (var rel in _files.Where(f => f.StartsWith("Pack/", StringComparison.OrdinalIgnoreCase) && f.EndsWith(".pack.zs", StringComparison.OrdinalIgnoreCase)))
        {
            try { if (_readPlain(rel) is { } plain) packs.Add((rel, GameSarc.Read(plain))); }
            catch { whole = false; }   // a pack that can't be read refers to nothing
        }
        // an RSDB table is one BYML document: read as a pack with that one member
        var actorRows = new List<(string Table, byte[] Plain)>();
        foreach (var rel in _files.Where(f => f.StartsWith("RSDB/", StringComparison.OrdinalIgnoreCase) && f.EndsWith(".byml.zs", StringComparison.OrdinalIgnoreCase)))
        {
            try
            {
                if (_readPlain(rel) is not { } plain) continue;
                packs.Add((rel, new Dictionary<string, byte[]> { [Path.GetFileName(rel)] = plain }));
                if (IsActorTable(rel)) actorRows.Add((Path.GetFileName(rel).Split('.')[0], plain));
            }
            catch { whole = false; }
        }
        var res = Referenced(packs);
        // a new actor the mod registers in the game's actor tables (e.g. a new armour actor: rows in
        // ActorInfo, GameActorInfo and PouchActorInfo) is loaded through that row, so its pack is no stray file
        foreach (var (table, plain) in actorRows)
            foreach (var id in RowIds(plain)) res.TryAdd(ActorPack(id), $"{table} (row {id})");
        // a sound bank's streamed cue plays from Sound/Resource/Stream/<cue>.bwav: a mod whose own bank streams a cue
        // the game keeps in the bank (the dress fix's Malon voice) ships that file, and the game loads it. The banks
        // (14 MB each for Link's) are read only when the mod has a stream file the game doesn't.
        bool newStreams = _files.Any(f => f.StartsWith("Sound/Resource/Stream/", StringComparison.OrdinalIgnoreCase) && !(_game?.Exists(f) ?? false));
        foreach (var rel in _files.Where(f => newStreams && f.StartsWith("Sound/Resource/", StringComparison.OrdinalIgnoreCase) && f.EndsWith(".bars.zs", StringComparison.OrdinalIgnoreCase)))
        {
            try
            {
                if (_readPlain(rel) is not { } plain) continue;
                string bank = Path.GetFileName(rel)[..^".bars.zs".Length];
                foreach (var cue in StreamedCues(plain)) res.TryAdd(Stream(cue), $"{bank} (sound {cue})");
            }
            catch { whole = false; }   // a bank that can't be read names nothing
        }
        return res;
    }

    /// The file a streamed sound cue plays from.
    public static string Stream(string cue) => $"Sound/Resource/Stream/{cue}.bwav";

    /// The cues of a sound bank (BARS) that stream from Sound/Resource/Stream/ (AMTA type 3, as
    /// <see cref="Sound.BarsEntry.Type"/> reads it): only each entry's AMTA header is read, not its audio.
    internal static IEnumerable<string> StreamedCues(byte[] bars)
    {
        if (bars.Length < 0x10 || !bars.AsSpan(0, 4).SequenceEqual("BARS"u8)) yield break;
        int n = (int)U32(bars, 0x0C);
        int tbl = 0x10 + 4 * n;
        for (int i = 0; i < n; i++)
        {
            if (tbl + 8 * i + 4 > bars.Length) yield break;
            int ao = (int)U32(bars, tbl + 8 * i);
            if (ao < 0 || ao + 0x30 > bars.Length || !bars.AsSpan(ao, 4).SequenceEqual("AMTA"u8)) continue;
            if ((U32(bars, ao + 0x2C) & 0xFF) != 3) continue;
            int nameAt = ao + 0x24 + (int)U32(bars, ao + 0x24);
            if (nameAt < 0 || nameAt >= bars.Length) continue;
            int z = bars.AsSpan(nameAt).IndexOf((byte)0);
            if (z <= 0) continue;
            yield return System.Text.Encoding.UTF8.GetString(bars, nameAt, z);
        }

        static uint U32(byte[] b, int o) => System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(b.AsSpan(o));
    }

    /// The RSDB tables whose rows are actors by name: a row there is what makes the game load Pack/Actor/&lt;id&gt;.pack.zs.
    static bool IsActorTable(string rel)
    {
        string name = Path.GetFileName(rel).Split('.')[0];
        return name is "ActorInfo" or "GameActorInfo" or "PouchActorInfo";
    }

    static IEnumerable<string> RowIds(byte[] plain)
    {
        object? doc;
        try { doc = Containers.GameByml.ParsePlain(plain); } catch { yield break; }
        if (doc is not List<object?> rows) yield break;
        foreach (var r in rows)
            if (r is Dictionary<string, object?> row && row.GetValueOrDefault(RsdbTable.IdKey) is string { Length: > 0 } id) yield return id;
    }

    /// Does the game load this file of the mod, and why (or why not)?
    public LoadAnswer Loads(string rel)
    {
        if (_game == null) return new(rel, LoadReason.NoGame);
        if (_game.Exists(rel)) return new(rel, LoadReason.GameFile);
        if (!rel.EndsWith(".zs", StringComparison.OrdinalIgnoreCase) && _game.Exists(rel + ".zs")) return new(rel, LoadReason.NeedsCompressing, Suggestion: rel + ".zs");
        if (_hasModels && rel.StartsWith("Tex/", StringComparison.OrdinalIgnoreCase)) return new(rel, LoadReason.OwnTexture);   // before reading packs
        if (Referenced().TryGetValue(rel, out var by)) return new(rel, LoadReason.Referenced, by);
        return new(rel, LoadReason.NotLoaded, Suggestion: _game.SuggestPath(rel));
    }
}
