using System.Collections.Concurrent;
using OotModStudio.Catalog;
using OotModStudio.Containers;
using OotModStudio.Mods;

namespace OotModStudio.Import.Physics;

/// The actor-pack half of the cloth transplant. The game only simulates the cloth meshes the target's actor pack names:
///  * Phive/ClothParam/&lt;Target&gt;.phive__ClothParam.bgyml - MeshList (one entry per SimulationMesh_* in the cloth
///    file: base bone, preset, particle settings), CollidableList, HktPath (the cloth file);
///  * the ControllerSetParam whose ClothList points at the cloth file - ClothReaction / ClothAdvandecOption per mesh.
/// With her cloth file under the target's name but the target's settings still listing his meshes (Young Link:
/// SimulationMesh_Hood, _FrontHair_A_R, ...), none of hers (SimulationMesh_HairSide, _HairBack, ...) run and her hair
/// stays where the skin puts it - a solid block. <see cref="Rewrite"/> gives the target's pack her settings: her
/// ClothParam (HktPath kept as the target's, base bones renamed as the merged skeleton renamed them) and her
/// ClothReaction / ClothAdvandecOption lists, with any reaction files the target's pack lacks copied from hers.
public static class ClothPack
{
    public sealed class Result
    {
        public required string PackRomfsPath { get; init; }
        public byte[] PlainPack { get; set; } = [];
        public List<string> Notes { get; } = [];
        public List<string> Warnings { get; } = [];
    }

    static readonly ConcurrentDictionary<string, (string Path, Dictionary<string, byte[]> Files)?> PackCache = new(StringComparer.OrdinalIgnoreCase);

    /// <param name="clothMeshes">the SimulationMesh names in the cloth file written for the target</param>
    public static Result? Rewrite(Studio studio, string targetModel, string madeFromModel, SkeletonMerge merge, IReadOnlyCollection<string> clothMeshes, out string? why)
    {
        why = null;
        string tName = ClothTransplant.ModelName(targetModel), mName = ClothTransplant.ModelName(madeFromModel);
        if (FindPack(studio, tName) is not { } tp) { why = $"no actor pack with {tName}'s cloth settings found"; return null; }
        return Rewrite(studio, tp, tName, mName, merge, clothMeshes, out why);
    }

    /// The same for every actor whose cloth the target's file is: one left with the old list would name meshes the file no
    /// longer has. Null when any of them can't be written.
    public static List<Result>? RewriteAll(Studio studio, string targetModel, string madeFromModel, SkeletonMerge merge, IReadOnlyCollection<string> clothMeshes, out string? why)
    {
        why = null; string tName = ClothTransplant.ModelName(targetModel), mName = ClothTransplant.ModelName(madeFromModel); var res = new List<Result>();
        foreach (var actor in Actors(studio, tName))
        {
            string path = ResourcePaths.ActorPack(actor);
            if (Rewrite(studio, (path, GameSarc.Read(PlainOf(studio, path))), tName, mName, merge, clothMeshes, out why) is not { } r) { why = $"{actor}: {why}"; return null; }
            // the player's settings name one reaction no pack of the game has, his own neither
            r.Warnings.RemoveAll(w => w.Contains("Phive/ClothReaction/", StringComparison.Ordinal)); res.Add(r);
        }
        if (res.Count == 0) { why = $"no actor pack with {tName}'s cloth settings found"; return null; }
        return res;
    }

    static readonly ConcurrentDictionary<string, Dictionary<string, List<string>>> Wearers = new(StringComparer.Ordinal);

    /// The actors whose pack makes the game run this model's cloth file, in order of their names.
    public static IReadOnlyList<string> Actors(Studio studio, string model) => Wearers.GetOrAdd(studio.DumpKey, _ =>
    {
        // whoever plays animations: all characters
        var found = new ConcurrentBag<(string Cloth, string Actor)>();
        Parallel.ForEach(ActorIndex.For(studio).Actors.Values.Where(a => a.AnimationResources.Count > 0), Workspace.Throttle.CpuOptions(), a =>
        {
            string path = ResourcePaths.ActorPack(a.Name);
            if (studio.Vanilla?.Read(path) is { } raw) {
                var files = GameSarc.Read(studio.Game.Decompress(raw, path));
                foreach (var f in files.Keys.Where(f => f.StartsWith(ParamFolder, StringComparison.Ordinal)))
                    if (f[ParamFolder.Length..].Split('.')[0] is var cloth && FindControllerSet(files, cloth).File != null) found.Add((cloth, a.Name));
            }
        });
        return found.Distinct().GroupBy(x => x.Cloth).ToDictionary(g => g.Key, g => g.Select(x => x.Actor).Order(StringComparer.Ordinal).ToList(), StringComparer.Ordinal);
    }).GetValueOrDefault(model) ?? [];

    /// The bones the character's helper-bone documents put in place each frame, after the clip.
    public static HashSet<string> HelperBones(Studio studio, string model)
    {
        var res = new HashSet<string>(StringComparer.Ordinal);
        foreach (var actor in Actors(studio, model))
        {
            var files = GameSarc.Read(PlainOf(studio, ResourcePaths.ActorPack(actor)));
            if (FindControllerSet(files, model).File is not { } set) continue;
            foreach (var h in Load(files, set)?.GetValueOrDefault("HelperBoneList") as List<object?> ?? [])
                if (Byml.AsDict(h)?.Str("FilePath") is { Length: > 0 } path)
                    foreach (var e in Load(files, ActorPacks.Normalize(path))?.GetValueOrDefault("DrivenParams") as List<object?> ?? [])
                        if (Byml.AsDict(e)?.Str("BoneName") is { } b) res.Add(b);
        }
        return res;
    }

    /// A pack from an earlier build with the game's own cloth settings for this model: a build that ships no cloth of its own
    /// must not go on naming the meshes the last one had.
    public static byte[] WithGameCloth(byte[] pack, byte[] game, string model)
    {
        var (now, was) = (GameSarc.Read(pack), GameSarc.Read(game)); bool changed = false;
        foreach (var f in new[] { ClothParamFile(model), FindControllerSet(was, model).File }.OfType<string>())
            if (was.TryGetValue(f, out var b) && !(now.TryGetValue(f, out var n) && n.AsSpan().SequenceEqual(b))) { now[f] = b; changed = true; }
        return changed ? GameSarc.Write(now, pack) : pack;
    }

    static Result? Rewrite(Studio studio, (string Path, Dictionary<string, byte[]> Files) tp, string tName, string mName, SkeletonMerge merge, IReadOnlyCollection<string> clothMeshes, out string? why)
    {
        why = null;
        if (FindPack(studio, mName) is not { } mp) { why = $"no actor pack with {mName}'s cloth settings found"; return null; }

        string tCpFile = ClothParamFile(tName), mCpFile = ClothParamFile(mName);
        var tCp = Load(tp.Files, tCpFile);
        var mCp = Load(mp.Files, mCpFile);
        if (tCp == null || mCp == null) { why = "a ClothParam couldn't be read"; return null; }
        var (tCspFile, tCspRaw) = FindControllerSet(tp.Files, tName);
        var (mCspFile, _) = FindControllerSet(mp.Files, mName);
        if (tCspFile == null || tCspRaw == null || mCspFile == null || Load(mp.Files, mCspFile) is not { } mCsp) { why = "a ControllerSetParam with the cloth list couldn't be found"; return null; }
        if (!GameByml.PlainRoundTrips(tp.Files[tCspFile])) { why = $"{tCspFile} can't be rewritten safely"; return null; }

        var res = new Result { PackRomfsPath = tp.Path };

        // ClothParam: hers, pointing at the target's cloth file
        var cp = new Dictionary<string, object?>(mCp, StringComparer.Ordinal);
        cp.Remove("$parent");
        if (tCp.GetValueOrDefault("HktPath") is string hkt) cp["HktPath"] = hkt;
        int renamed = 0;
        var meshNames = new List<string>();
        if (cp.GetValueOrDefault("MeshList") is List<object?> ml)
        {
            var copy = new List<object?>();
            foreach (var e in ml)
            {
                if (e is not Dictionary<string, object?> d) { copy.Add(e); continue; }
                var nd = new Dictionary<string, object?>(d, StringComparer.Ordinal);
                if (nd.GetValueOrDefault("BaseBone") is string bb && merge.ClothName(bb) is { } nb && nb != bb) { nd["BaseBone"] = nb; renamed++; }
                if (nd.GetValueOrDefault("Name") is string n) meshNames.Add(n);
                copy.Add(nd);
            }
            cp["MeshList"] = copy;
        }
        var missing = meshNames.Where(n => !clothMeshes.Contains(n)).ToList();
        if (missing.Count > 0) res.Warnings.Add($"physics: cloth settings name meshes the cloth file doesn't have: {string.Join(", ", missing)}");

        // ControllerSetParam: her per-mesh reactions and options
        var csp = new Dictionary<string, object?>(tCspRaw, StringComparer.Ordinal);
        var referenced = new List<string>();
        foreach (var key in new[] { "ClothReaction", "ClothAdvandecOption" })
        {
            if (mCsp.GetValueOrDefault(key) is List<object?> list)
            {
                csp[key] = list;
                foreach (var e in list)
                    if (e is Dictionary<string, object?> d && d.GetValueOrDefault("FilePath") is string fp && fp.Length > 0) referenced.Add(ActorPacks.Normalize(fp));
            }
            else csp.Remove(key);
        }

        var files = new Dictionary<string, byte[]>(tp.Files, StringComparer.Ordinal)
        {
            [tCpFile] = GameByml.WritePlain(cp, Version(tp.Files[tCpFile])),
            [tCspFile] = GameByml.WritePlain(csp, Version(tp.Files[tCspFile])),
        };
        int copied = 0;
        foreach (var f in referenced.Distinct())
            if (!files.ContainsKey(f))
            {
                if (mp.Files.TryGetValue(f, out var b)) { files[f] = b; copied++; }
                else res.Warnings.Add($"physics: {f} (a cloth reaction file) isn't in {mName}'s pack");
            }

        res.PlainPack = GameSarc.Write(files, PlainOf(studio, tp.Path));
        res.Notes.Add($"physics: {tp.Path} now lists {Pretty(mName)}'s {meshNames.Count} cloth meshes ({string.Join(", ", meshNames.Select(n => n.Replace("SimulationMesh_", "")))}){(renamed > 0 ? $", {renamed} base bones renamed" : "")}{(copied > 0 ? $", {copied} reaction files added" : "")}");
        return res;
    }

    // ------------------------------------------------------------------ meshes beside an actor's own

    /// What an actor's settings say about cloth meshes that were put into its file (<see cref="ClothAdd"/>): a mesh the
    /// settings don't list isn't run.
    public sealed class Rows
    {
        /// The names the rows are for: they take the place of the actor's own rows of the same name.
        public required HashSet<string> Names { get; init; }
        public required List<Dictionary<string, object?>> Meshes { get; init; }
        public required IReadOnlyList<string> Collidables { get; init; }
        /// By list ("ClothReaction": wind and water; "ClothAdvandecOption").
        public Dictionary<string, List<Dictionary<string, object?>>> PerMesh { get; } = new(StringComparer.Ordinal);
        /// The files those name, for a pack without them.
        public Dictionary<string, byte[]> Files { get; } = new(StringComparer.Ordinal);

        /// <param name="pack">the pack of the character the meshes come from</param>
        /// <param name="set">its ControllerSetParam</param>
        /// <param name="param">its ClothParam</param>
        /// <param name="meshes">each mesh's name there, and in the file it was put into</param>
        /// <param name="bone">a bone's name there -> on the wearer</param>
        public static Rows Of(IReadOnlyDictionary<string, byte[]> pack, Dictionary<string, object?> set, Dictionary<string, object?> param,
                              IReadOnlyList<(string From, string As)> meshes, IReadOnlyList<string> collidables, Func<string, string?>? bone = null)
        {
            var names = meshes.ToDictionary(m => m.From, m => m.As, StringComparer.Ordinal);
            List<Dictionary<string, object?>> Pick(Dictionary<string, object?> doc, string list) => ListOf(doc, list).Where(r => r.GetValueOrDefault("Name") is string n && names.ContainsKey(n)).Select(r =>
            {
                var row = ActorPacks.Clone(r); row["Name"] = names[(string)row["Name"]!];
                if (row.GetValueOrDefault("BaseBone") is string b && bone?.Invoke(b) is { } now) row["BaseBone"] = now;
                return row;
            }).ToList();
            var res = new Rows { Names = names.Values.ToHashSet(StringComparer.Ordinal), Meshes = Pick(param, "MeshList"), Collidables = collidables };
            foreach (var key in PerMeshLists)
                foreach (var row in res.PerMesh[key] = Pick(set, key))
                    if (row.GetValueOrDefault("FilePath") is string { Length: > 0 } f && ActorPacks.Normalize(f) is var m && pack.TryGetValue(m, out var bytes)) res.Files[m] = bytes;
            return res;
        }

        /// The rows of a game character's meshes, from the pack that runs them; null when none does.
        public static Rows? Of(Studio studio, string model, IReadOnlyList<(string From, string As)> meshes, IReadOnlyList<string> collidables, Func<string, string?>? bone = null)
        {
            foreach (var actor in Actors(studio, model))
            {
                var files = GameSarc.Read(PlainOf(studio, ResourcePaths.ActorPack(actor)));
                if (FindControllerSet(files, model).File is not { } set || Load(files, set) is not { } s || Load(files, ClothParamFile(model)) is not { } p) continue;
                var rows = Of(files, s, p, meshes, collidables, bone);
                if (rows.Meshes.Count == meshes.Count) return rows;
            }
            return null;
        }
    }

    static readonly string[] PerMeshLists = ["ClothReaction", "ClothAdvandecOption"];

    internal static List<Dictionary<string, object?>> ListOf(Dictionary<string, object?> d, string key) => d.GetValueOrDefault(key) is List<object?> l ? l.OfType<Dictionary<string, object?>>().ToList() : [];

    /// <param name="Members">the members added</param>
    /// <param name="PhysicsRef">what the actor's own settings named before (null: nothing of its own)</param>
    public sealed record OwnCloth(byte[] Plain, List<string> Members, string? PhysicsRef);

    /// Gives one actor a cloth file and settings of its own: new members named after the actor, which its own PhysicsRef
    /// names. The game knows a pack member by its path alone, whichever pack it was loaded from, and the player's cloth
    /// settings are in Dark Link's, young Link's and the opening's packs too: a member changed in place would count for
    /// them, whose models lack the added bones. So nothing is changed but the actor's own ActorParam. Null when it runs
    /// no cloth.
    /// <param name="clothFor">the cloth file it runs now -> the new one's name and the rows of what was put into it</param>
    public static OwnCloth? WithOwnCloth(byte[] plain, string actor, string tag, Func<string, (string Name, Rows Rows)> clothFor)
    {
        var files = GameSarc.Read(plain);
        var template = new Dictionary<string, byte[]>(files, StringComparer.Ordinal);
        string actorKey = ResourcePaths.ActorParamMember(actor);
        if (ActorPacks.Doc(files, actorKey) is not { } doc || ComponentOf(files, actor, "PhysicsRef") is not { } phys || ActorPacks.Doc(files, phys) is not { } physDoc) return null;
        if (ActorPacks.Merged(files, phys)?.GetValueOrDefault("ControllerSetPath") is not string setRef || ActorPacks.Doc(files, ResourcePaths.Member(setRef)) is not { } setDoc) return null;
        var full = ActorPacks.Merged(files, ResourcePaths.Member(setRef))!;
        if (full.GetValueOrDefault("ClothList") is not List<object?> { Count: > 0 } list || list[0] is not Dictionary<string, object?> first || first.GetValueOrDefault("Path") is not string source || ResourcePaths.ClothName(source) is not { } sourceName) return null;

        string name = actor + tag; var members = new List<string>();
        void Put(string member, Dictionary<string, object?> d) { ActorPacks.Put(files, member, d, template); if (!template.ContainsKey(member)) members.Add(member); }
        var (clothName, rows) = clothFor(sourceName);

        // ---- which file, and how each simulation reacts
        var set = ActorPacks.Clone(setDoc);
        var lists = ActorPacks.Clone(full["ClothList"]) as List<object?>;
        ((Dictionary<string, object?>)lists![0]!)["Path"] = ResourcePaths.ClothRef(clothName);
        set["ClothList"] = lists;
        foreach (var key in PerMeshLists)
            if (full.GetValueOrDefault(key) is List<object?> own) set[key] = PerMesh(own, rows, key, files, members);

        // ---- the cloth's list of simulations and collision shapes
        if (full.GetValueOrDefault("Cloth") is List<object?> cps)
        {
            var copy = (List<object?>)ActorPacks.Clone(cps)!;
            foreach (var row in copy.OfType<Dictionary<string, object?>>())
            {
                if (row.GetValueOrDefault("FilePath") is not string f || ActorPacks.Merged(files, ResourcePaths.Member(f)) is not { } param || param.GetValueOrDefault("HktPath") as string != ResourcePaths.ClothRef(sourceName, ".hkt")) continue;
                string member = ResourcePaths.ClothParamMember(name);
                Put(member, WithRows(param, rows, clothName));
                row["FilePath"] = ResourcePaths.WorkRef(member);
            }
            set["Cloth"] = copy;
        }
        string cs = $"Phive/ControllerSetParam/{name}.phive__ControllerSetParam.bgyml", ph = $"Component/Physics/{name}.engine__component__PhysicsParam.bgyml";
        Put(cs, set);
        var physics = ActorPacks.Clone(physDoc);
        physics["ControllerSetPath"] = ResourcePaths.WorkRef(cs);
        Put(ph, physics);

        // ---- the actor's own settings name them
        var actorDoc = ActorPacks.Clone(doc);
        if (actorDoc.GetValueOrDefault("Components") is not Dictionary<string, object?> comps) actorDoc["Components"] = comps = new Dictionary<string, object?>(StringComparer.Ordinal);
        var was = comps.GetValueOrDefault("PhysicsRef") as string;
        comps["PhysicsRef"] = ResourcePaths.PackRef(ph);
        Put(actorKey, actorDoc);
        return new OwnCloth(ActorPacks.WriteSarc(plain, files), members, was);
    }

    static string? ComponentOf(IReadOnlyDictionary<string, byte[]> files, string actor, string key) =>
        ActorPacks.Merged(files, ResourcePaths.ActorParamMember(actor))?.GetValueOrDefault("Components") is Dictionary<string, object?> c && c.GetValueOrDefault(key) is string s ? ResourcePaths.Member(s) : null;

    static bool For(object? row, Rows rows) => row is Dictionary<string, object?> d && d.GetValueOrDefault("Name") is string n && rows.Names.Contains(n);

    static List<object?> PerMesh(List<object?> own, Rows rows, string key, Dictionary<string, byte[]> files, List<string> members)
    {
        var res = (List<object?>)ActorPacks.Clone(own)!;
        res.RemoveAll(r => For(r, rows));
        foreach (var r in rows.PerMesh[key])
        {
            res.Add(ActorPacks.Clone(r));
            // the reaction's own file, where this pack hasn't got it (the same file the other's has)
            if (r.GetValueOrDefault("FilePath") is string { Length: > 0 } f && ResourcePaths.Member(f) is var m && !files.ContainsKey(m) && rows.Files.TryGetValue(m, out var bytes)) { files[m] = bytes; members.Add(m); }
        }
        return res;
    }

    static Dictionary<string, object?> WithRows(Dictionary<string, object?> param, Rows rows, string clothName)
    {
        var p = ActorPacks.Clone(param);
        p.Remove("$parent");
        p["HktPath"] = ResourcePaths.ClothRef(clothName, ".hkt");
        var meshes = (List<object?>)p["MeshList"]!;
        meshes.RemoveAll(r => For(r, rows));
        meshes.AddRange(rows.Meshes.Select(r => (object?)ActorPacks.Clone(r)));
        var cols = p.GetValueOrDefault("CollidableList") as List<object?> ?? [];
        cols.AddRange(rows.Collidables.Select(c => (object?)new Dictionary<string, object?>(StringComparer.Ordinal) { ["ForReplace"] = false, ["Name"] = c }));
        p["CollidableList"] = cols;
        return p;
    }

    /// The game's packs that carry a member an edited pack changed: empty is right, since the first pack loaded decides for all.
    public static List<string> OthersWith(Studio studio, string packPath, byte[] edited)
    {
        var now = GameSarc.Read(edited); var was = GameSarc.Read(PlainOf(studio, packPath)); var res = new ConcurrentBag<string>();
        var changed = now.Where(kv => was.TryGetValue(kv.Key, out var b) && !b.AsSpan().SequenceEqual(kv.Value)).Select(kv => kv.Key).ToList();
        Parallel.ForEach(studio.Vanilla!.Paths.Where(p => p != packPath && p.StartsWith("Pack/Actor/", StringComparison.Ordinal) && p.EndsWith(".pack.zs", StringComparison.Ordinal)), Workspace.Throttle.CpuOptions(), p =>
        {
            var files = GameSarc.Read(PlainOf(studio, p));
            foreach (var m in changed.Where(files.ContainsKey)) res.Add($"{m} in {p}");
        });
        return [.. res.Order(StringComparer.Ordinal)];
    }

    static string Pretty(string model) => model.Split('_').Where(p => p.Length > 2 && p is not ("Npc" or "Hylia" or "Child" or "Adult" or "Zora" or "Goron" or "Kokiri")).FirstOrDefault() ?? model;

    static ushort Version(byte[] byml) => (ushort)(byml[2] | byml[3] << 8);

    const string ParamFolder = "Phive/ClothParam/";
    public static string ClothParamFile(string model) => $"{ParamFolder}{model}.phive__ClothParam.bgyml";

    static byte[] PlainOf(Studio studio, string path) => studio.Game.Decompress(studio.Vanilla!.Read(path)!, path);

    /// The vanilla actor pack that holds this model's cloth settings (cached).
    public static (string Path, Dictionary<string, byte[]> Files)? FindPack(Studio studio, string model) => PackCache.GetOrAdd(model, m =>
    {
        if (studio.Vanilla is not { } v) return null;
        string want = ClothParamFile(m);
        var tokens = m.Split('_').Where(t => t.Length > 0).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var packs = v.Paths.Where(p => p.StartsWith("Pack/Actor/", StringComparison.Ordinal) && p.EndsWith(".pack.zs", StringComparison.Ordinal)).ToList();
        string Stem(string p) => p["Pack/Actor/".Length..^".pack.zs".Length];
        // exact name first, then packs whose name is made of the model's words (Npc_Hylia_Malon_Child for
        // Npc_Hylia_WC_Malon_Child), most shared words first
        var ranked = packs
            .Select(p => (p, words: Stem(p).Split('_')))
            .Where(x => Stem(x.p).Equals(m, StringComparison.OrdinalIgnoreCase) || x.words.All(tokens.Contains))
            .OrderByDescending(x => Stem(x.p).Equals(m, StringComparison.OrdinalIgnoreCase))
            .ThenByDescending(x => x.words.Length)
            .Select(x => x.p).Take(40);
        foreach (var p in ranked)
        {
            try
            {
                var files = GameSarc.Read(PlainOf(studio, p));
                if (files.ContainsKey(want)) return (p, files);
            }
            catch { }
        }
        return null;
    });

    /// A pack document with its $parent chain merged in (parents inside the same pack).
    static Dictionary<string, object?>? Load(Dictionary<string, byte[]> files, string file, int depth = 0)
    {
        if (depth > 16 || !files.TryGetValue(file, out var b) || !Containers.GameByml.IsByml(b)) return null;
        var d = Byml.AsDict(Containers.GameByml.ParsePlain(b));
        if (d != null && d.Str("$parent") is { Length: > 0 } parent && Load(files, ActorPacks.Normalize(parent), depth + 1) is { } p) d = Byml.Merge(p, d);
        return d;
    }

    /// The ControllerSetParam that loads this model's cloth (its ClothList path or Cloth file names the model).
    static (string? File, Dictionary<string, object?>? Raw) FindControllerSet(Dictionary<string, byte[]> files, string model)
    {
        string named = $"Phive/ControllerSetParam/{model}.phive__ControllerSetParam.bgyml";
        foreach (var (name, b) in files.OrderByDescending(kv => kv.Key == named))
        {
            if (!name.StartsWith("Phive/ControllerSetParam/", StringComparison.Ordinal) || !Containers.GameByml.IsByml(b)) continue;
            if (Byml.AsDict(Containers.GameByml.ParsePlain(b)) is not { } d) continue;
            bool mine = (d.GetValueOrDefault("ClothList") as List<object?>)?.Any(e => (Byml.AsDict(e)?.Str("Path") ?? "").Contains($"/{model}.", StringComparison.Ordinal)) == true
                     || (d.GetValueOrDefault("Cloth") as List<object?>)?.Any(e => (Byml.AsDict(e)?.Str("FilePath") ?? "").Contains($"/{model}.", StringComparison.Ordinal)) == true;
            if (mine) return (name, d);
        }
        return (null, null);
    }
}
