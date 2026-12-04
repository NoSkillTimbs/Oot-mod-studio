using System.Security.Cryptography;
using System.Text.Json;
using OotModStudio.Catalog;
using OotModStudio.Containers;
using OotModStudio.Import.Physics;
using OotModStudio.Mods;
using OotModStudio.Preview;

namespace OotModStudio.Import.Swap;

/// "Wear the cap": off takes Link's cap off and gives his bare head the hair he has in the opening, with the hair's
/// own physics; on puts the game's cap back. Only the cap and the hair change (<see cref="LinkCapModel"/>).
///
/// What is written: the wearer's model files in place (so the inventory's figure follows, and the mod isn't taken for
/// a character swap), a cloth file of a new name (<see cref="LinkCapCloth"/>), and in the packs that simulate the model
/// new members named after their actor, which the actor's own PhysicsRef names. No member the game has is changed
/// except the actor's own ActorParam, and no path another pack reads.
///
/// What each file was before is kept in the mod (.backups\link-cap): a file nobody changed since goes back to exactly
/// that, and one edited since keeps its edits and gets only the cap (and its settings) back.
public static class LinkCap
{
    const string OpeningModel = "Model/Player_Child_Op.Player_Child_Op.bfres.zs";
    const string OpeningActor = "Dm_Player_Child_Op";
    const string StoreFolder = "link-cap";
    const string Tag = "_NoCap";

    /// Someone who wears Link's cap. <paramref name="Hoods"/>: the armours that bring a cap of their own.
    public sealed record Wearer(string Key, string Words, string Fmdb, string[] Actors, string[] Hoods, bool Child)
    {
        public string Model => ResourcePaths.Model(Fmdb, Fmdb);
        internal LinkCapModel.Head Head => Child ? LinkCapModel.Head.Child : LinkCapModel.Head.Adult;
    }

    public static readonly IReadOnlyList<Wearer> Wearers =
    [
        new("adult", "Adult Link", "Player_Adult", ["Player_Adult", "PouchPlayer_Adult"], ["Armor_Adult_Goron", "Armor_Adult_Zora"], false),
        new("child", "Young Link", "Player_Child", ["Player_Child", "PouchPlayer_Child"], [], true),
        new("dark", "Dark Link", "Player_Adult_Dark", ["Enemy_MiddleBoss_DarkLink", "Enemy_MiddleBoss_DarkLink_Dictionary"], [], false),
    ];

    /// The wearer an actor or a model is, or null: that one wears no cap of Link's.
    public static Wearer? For(string? actorOrModel) => Wearers.FirstOrDefault(w => w.Fmdb == actorOrModel || w.Actors.Contains(actorOrModel));

    public sealed class Entry
    {
        public string RomfsPath { get; set; } = "";
        public string Wearer { get; set; } = "";
        /// "model", "pack" or "cloth".
        public string Kind { get; set; } = "";
        /// The mod had its own copy: kept at <see cref="Before"/> (relative to the store).
        public bool HadOwn { get; set; }
        public string? Before { get; set; }
        /// SHA-256 of the file written.
        public string Written { get; set; } = "";
        /// A pack: the actor, the members added, and the PhysicsRef its ActorParam had (null: none of its own).
        public string? Actor { get; set; }
        public List<string> Members { get; set; } = [];
        public string? PhysicsRef { get; set; }
    }

    public sealed class Record { public List<Entry> Files { get; set; } = []; }

    public sealed record Result(IReadOnlyList<ModWrite> Written, IReadOnlyList<string> Said);

    static string Store(string modRoot) => Path.Combine(modRoot, Backups.FolderName, StoreFolder);
    static string RecordFile(string modRoot) => Path.Combine(Store(modRoot), "record.json");

    static Record Read(string modRoot)
    {
        string f = RecordFile(modRoot);
        return File.Exists(f) ? JsonSerializer.Deserialize<Record>(File.ReadAllText(f)) ?? new Record() : new Record();
    }

    static void Save(string modRoot, Record r)
    {
        string f = RecordFile(modRoot);
        if (r.Files.Count == 0) { if (File.Exists(f)) File.Delete(f); return; }
        Directory.CreateDirectory(Path.GetDirectoryName(f)!);
        File.WriteAllText(f, JsonSerializer.Serialize(r, new JsonSerializerOptions { WriteIndented = true }));
    }

    static string Sha(byte[] b) => Convert.ToHexString(SHA256.HashData(b));

    /// Whether the wearer wears the cap in this mod (no mod: he does).
    public static bool Worn(string? modRoot, Wearer wearer)
    {
        if (string.IsNullOrEmpty(modRoot)) return true;
        try { return !Read(modRoot).Files.Any(e => e.Wearer == wearer.Key && e.Kind == "model" && ModdedRomfs.Override(modRoot, e.RomfsPath) != null); }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException) { return true; }
    }

    /// Why the cap can't be taken off in this mod, in one line; null: it can.
    public static string? WhyNot(Studio studio, string? modRoot, Wearer wearer)
    {
        if (studio.Vanilla == null) return "The game dump is needed.";
        if (modRoot == null || ModdedRomfs.Override(modRoot, ResourcePaths.ActorPack(wearer.Actors[0])) == null) return null;
        var files = GameSarc.Read(ModdedRomfs.Read(studio, ResourcePaths.ActorPack(wearer.Actors[0]), modRoot)!.Plain);
        return Component(files, wearer.Actors[0], "ModelInfoRef") is { } mi && ActorPacks.Merged(files, mi)?.GetValueOrDefault("FmdbName") is string f && f != wearer.Fmdb
            ? $"This mod puts another character's model on {wearer.Words}, so there's no cap to take off." : null;
    }

    static string? Component(IReadOnlyDictionary<string, byte[]> files, string actor, string key) =>
        ActorPacks.Merged(files, ResourcePaths.ActorParamMember(actor))?.GetValueOrDefault("Components") is Dictionary<string, object?> c && c.GetValueOrDefault(key) is string s ? ResourcePaths.Member(s) : null;

    // ------------------------------------------------------------------ the models

    /// The wearer's model bare-headed, from <paramref name="plain"/> (the mod's copy or the game's): for the preview
    /// and for writing alike.
    public static byte[] Bare(Studio studio, byte[] plain, Wearer wearer) => Bare(studio, plain, wearer, out _);

    static byte[] Bare(Studio studio, byte[] plain, Wearer wearer, out SkeletonMerge merge)
    {
        if (!studio.EnsureExternalStrings()) throw new InvalidOperationException("The game's string table couldn't be read: is the game dump set in Settings?");
        var opening = ModdedRomfs.ReadGame(studio, OpeningModel)?.Plain ?? throw new FileNotFoundException("The game dump has no opening Link (his hair comes from there).");
        var bare = LinkCapModel.TakeCapOff(plain, out int cap);
        if (cap == 0) throw new InvalidDataException($"This model of {wearer.Words} has no cap (it isn't the game's own), so it was left as it is.");
        return LinkCapModel.PutHairOn(bare, opening, wearer.Head, out merge);
    }

    /// An armour's model without its cap (the Goron and Zora tunics bring one); null: not one that does.
    public static byte[]? BareHood(byte[] plain) => LinkCapModel.TakeCapOff(plain, out int n) is var p && n > 0 ? p : null;

    /// The wearer's model as the mod has it (null: the game's), with or without the cap; null when it already is so.
    public static byte[]? Shown(Studio studio, string? modRoot, Wearer wearer, bool worn)
    {
        if (Worn(modRoot, wearer) == worn) return null;
        var now = ModdedRomfs.Read(studio, wearer.Model, modRoot) ?? throw new FileNotFoundException($"{wearer.Model} isn't in the game dump.");
        if (!worn) return Bare(studio, now.Plain, wearer);
        if (!studio.EnsureExternalStrings()) throw new InvalidOperationException("The game's string table couldn't be read: is the game dump set in Settings?");
        var e = Read(modRoot!).Files.First(x => x.Wearer == wearer.Key && x.RomfsPath == wearer.Model);
        byte[] before = e.Before != null ? Unpack(studio, File.ReadAllBytes(Path.Combine(Store(modRoot!), e.Before)), e.RomfsPath) : ModdedRomfs.ReadGame(studio, wearer.Model)!.Plain;
        return LinkCapModel.PutCapBack(now.Plain, before);
    }

    // ------------------------------------------------------------------ off and on

    /// Takes the cap off in the session's mod.
    public static Result Off(Studio studio, ModWriteSession session, Wearer wearer)
    {
        var mod = session.Mod ?? throw new InvalidOperationException("The cap is taken off in one mod.");
        if (WhyNot(studio, mod.Root, wearer) is { } why) throw new InvalidOperationException(why);
        var said = new List<string>(); var written = new List<ModWrite>();
        var rec = Read(mod.Root);
        var mine = rec.Files.Where(e => e.Wearer == wearer.Key).ToList();
        if (mine.Count > 0)
        {
            if (mine.All(e => File.Exists(mod.FileFor(e.RomfsPath)) && Sha(File.ReadAllBytes(mod.FileFor(e.RomfsPath))) == e.Written))
                return new Result([], [$"{wearer.Words} wears no cap in “{mod.Name}” already."]);
            // something changed since: put back what was, and start from it
            written.AddRange(On(studio, session, wearer).Written);
            rec = Read(mod.Root);
        }
        // everything is worked out before anything is written
        var model = ModdedRomfs.Read(studio, wearer.Model, mod.Root) ?? throw new FileNotFoundException($"{wearer.Model} isn't in the game dump.");
        var bare = Bare(studio, model.Plain, wearer, out var merge);
        var plan = new List<(string Path, byte[] Plain, Entry Entry)> { (wearer.Model, bare, new Entry { Kind = "model" }) };
        foreach (var h in wearer.Hoods)
            if (ModdedRomfs.Read(studio, ResourcePaths.Model(h, h), mod.Root) is { } hood && BareHood(hood.Plain) is { } off)
                plan.Add((ResourcePaths.Model(h, h), off, new Entry { Kind = "model" }));
        var cloths = new Dictionary<string, (string Name, LinkCapCloth.Merged Cloth)>(StringComparer.Ordinal);
        var openingPack = GameSarc.Read(ModdedRomfs.ReadGame(studio, ResourcePaths.ActorPack(OpeningActor))!.Plain);
        var wearerRest = PreviewModelLoader.Load(model.Plain);
        var openingRest = PreviewModelLoader.Load(ModdedRomfs.ReadGame(studio, OpeningModel)!.Plain);
        foreach (var actor in wearer.Actors)
        {
            string path = ResourcePaths.ActorPack(actor);
            if (ModdedRomfs.Read(studio, path, mod.Root) is not { } pack) continue;
            (string Name, LinkCapCloth.Merged Cloth) ClothFor(string source)
            {
                if (cloths.TryGetValue(source, out var c)) return c;
                var own = ModdedRomfs.Read(studio, ResourcePaths.Cloth(source), mod.Root)?.Plain ?? throw new FileNotFoundException($"{ResourcePaths.Cloth(source)} isn't in the game dump.");
                var opening = ModdedRomfs.ReadGame(studio, ResourcePaths.Cloth("Player_Child_Op"))!.Plain;
                c = (wearer.Fmdb + Tag + (cloths.Count > 0 ? "_" + cloths.Count : ""), LinkCapCloth.PutHairIn(own, opening, wearerRest, openingRest, merge, wearer.Head));
                plan.Add((ResourcePaths.Cloth(c.Name), c.Cloth.Bphcl, new Entry { Kind = "cloth" }));
                return cloths[source] = c;
            }
            if (EditPack(pack.Plain, actor, openingPack, ClothFor) is { } edit) plan.Add((path, edit.Plain, edit.Entry));
        }
        foreach (var (path, plain, e) in plan)
        {
            string file = mod.FileFor(path);
            e.RomfsPath = path; e.Wearer = wearer.Key; e.HadOwn = File.Exists(file);
            if (e.HadOwn)
            {
                e.Before = Path.Combine("before", path.Replace('/', Path.DirectorySeparatorChar));
                string keep = Path.Combine(Store(mod.Root), e.Before);
                Directory.CreateDirectory(Path.GetDirectoryName(keep)!);
                File.Copy(file, keep, overwrite: true);
            }
            // the record first: a write that stops half-way can still be taken back
            rec.Files.Add(e); Save(mod.Root, rec);
            var w = session.Write(path, plain);
            e.Written = Sha(File.ReadAllBytes(w.File));
            Save(mod.Root, rec);
            written.Add(w);
        }
        said.Add($"{wearer.Words}'s cap is off in “{mod.Name}”; he has his hair from the opening, physics included.");
        return new Result(written, said);
    }

    /// Gives an actor's pack its own physics settings with the opening's hair; null when it simulates no cloth.
    static (byte[] Plain, Entry Entry)? EditPack(byte[] plain, string actor, Dictionary<string, byte[]> openingPack, Func<string, (string Name, LinkCapCloth.Merged Cloth)> clothFor)
    {
        var files = GameSarc.Read(plain);
        var template = new Dictionary<string, byte[]>(files, StringComparer.Ordinal);
        string actorKey = ResourcePaths.ActorParamMember(actor);
        if (ActorPacks.Doc(files, actorKey) is not { } doc || Component(files, actor, "PhysicsRef") is not { } phys || ActorPacks.Doc(files, phys) is not { } physDoc) return null;
        if (ActorPacks.Merged(files, phys)?.GetValueOrDefault("ControllerSetPath") is not string setRef || ActorPacks.Doc(files, ResourcePaths.Member(setRef)) is not { } setDoc) return null;
        var full = ActorPacks.Merged(files, ResourcePaths.Member(setRef))!;
        if (full.GetValueOrDefault("ClothList") is not List<object?> { Count: > 0 } list || list[0] is not Dictionary<string, object?> first || first.GetValueOrDefault("Path") is not string source || ResourcePaths.ClothName(source) is not { } sourceName) return null;

        string name = actor + Tag;
        var entry = new Entry { Kind = "pack", Actor = actor };
        void Put(string member, Dictionary<string, object?> d) { ActorPacks.Put(files, member, d, template); if (!template.ContainsKey(member)) entry.Members.Add(member); }
        var (clothName, cloth) = clothFor(sourceName);
        var from = ActorPacks.Merged(openingPack, ResourcePaths.Member((string)ActorPacks.Merged(openingPack, Component(openingPack, OpeningActor, "PhysicsRef")!)!["ControllerSetPath"]!))!;
        static List<Dictionary<string, object?>> Rows(Dictionary<string, object?> d, string key) => d.GetValueOrDefault(key) is List<object?> l ? l.OfType<Dictionary<string, object?>>().ToList() : [];
        var hair = cloth.Added.Concat(cloth.Replaced).ToHashSet(StringComparer.Ordinal);

        // ---- which file, and how each simulation reacts
        var set = ActorPacks.Clone(setDoc);
        var lists = ActorPacks.Clone(full["ClothList"]) as List<object?>;
        ((Dictionary<string, object?>)lists![0]!)["Path"] = ResourcePaths.ClothRef(clothName);
        set["ClothList"] = lists;
        foreach (var key in new[] { "ClothReaction", "ClothAdvandecOption" })
        {
            if (full.GetValueOrDefault(key) is not List<object?> own) continue;
            var rows = (List<object?>)ActorPacks.Clone(own)!;
            rows.RemoveAll(r => r is Dictionary<string, object?> d && d.GetValueOrDefault("Name") is string n && hair.Contains(n));
            foreach (var r in Rows(from, key).Where(r => r.GetValueOrDefault("Name") is string n && hair.Contains(n)))
            {
                rows.Add(ActorPacks.Clone(r));
                // the reaction's own file, where this pack hasn't got it (the same file the opening's has)
                if (r.GetValueOrDefault("FilePath") is string { Length: > 0 } f && ResourcePaths.Member(f) is var m && !files.ContainsKey(m) && openingPack.TryGetValue(m, out var bytes)) { files[m] = bytes; entry.Members.Add(m); }
            }
            set[key] = rows;
        }

        // ---- the cloth's list of simulations and collision shapes
        if (full.GetValueOrDefault("Cloth") is List<object?> cps)
        {
            var copy = (List<object?>)ActorPacks.Clone(cps)!;
            var openingParam = ActorPacks.Merged(openingPack, ResourcePaths.Member((string)Rows(from, "Cloth")[0]["FilePath"]!))!;
            foreach (var row in copy.OfType<Dictionary<string, object?>>())
            {
                if (row.GetValueOrDefault("FilePath") is not string f || ActorPacks.Merged(files, ResourcePaths.Member(f)) is not { } param || param.GetValueOrDefault("HktPath") as string != ResourcePaths.ClothRef(sourceName, ".hkt")) continue;
                var p = ActorPacks.Clone(param);
                p.Remove("$parent");
                p["HktPath"] = ResourcePaths.ClothRef(clothName, ".hkt");
                var meshes = (List<object?>)p["MeshList"]!;
                meshes.RemoveAll(r => r is Dictionary<string, object?> d && d.GetValueOrDefault("Name") is string n && hair.Contains(n));
                meshes.AddRange(Rows(openingParam, "MeshList").Where(r => r.GetValueOrDefault("Name") is string n && hair.Contains(n)).Select(r => (object?)ActorPacks.Clone(r)));
                var cols = p.GetValueOrDefault("CollidableList") as List<object?> ?? [];
                cols.AddRange(cloth.Collidables.Select(c => (object?)new Dictionary<string, object?>(StringComparer.Ordinal) { ["ForReplace"] = false, ["Name"] = c }));
                p["CollidableList"] = cols;
                string member = ResourcePaths.ClothParamMember(name);
                Put(member, p);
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
        entry.PhysicsRef = comps.GetValueOrDefault("PhysicsRef") as string;
        comps["PhysicsRef"] = ResourcePaths.PackRef(ph);
        Put(actorKey, actorDoc);
        return (ActorPacks.WriteSarc(plain, files), entry);
    }

    /// Puts the game's cap back on in the session's mod: only what <see cref="Off"/> wrote goes.
    public static Result On(Studio studio, ModWriteSession session, Wearer wearer)
    {
        var mod = session.Mod ?? throw new InvalidOperationException("The cap is put back in one mod.");
        if (!studio.EnsureExternalStrings()) throw new InvalidOperationException("The game's string table couldn't be read: is the game dump set in Settings?");
        var rec = Read(mod.Root);
        var written = new List<ModWrite>(); var said = new List<string>();
        var mine = rec.Files.Where(e => e.Wearer == wearer.Key).ToList();
        if (mine.Count == 0) return new Result([], [$"{wearer.Words} wears the cap in “{mod.Name}” already."]);
        // packs first: nothing names the cloth file any more when it goes
        foreach (var e in mine.OrderBy(e => e.Kind switch { "pack" => 0, "model" => 1, _ => 2 }))
        {
            string file = mod.FileFor(e.RomfsPath);
            string? keep = e.Before != null ? Path.Combine(Store(mod.Root), e.Before) : null;
            if (File.Exists(file))
            {
                byte[] raw = File.ReadAllBytes(file);
                byte[]? was = keep != null ? File.ReadAllBytes(keep) : null;
                if (Sha(raw) == e.Written || e.Kind == "cloth") Back(e.RomfsPath, was);
                else
                {
                    // edited since: its edits stay
                    byte[] now = Unpack(studio, raw, e.RomfsPath);
                    byte[]? game = ModdedRomfs.ReadGame(studio, e.RomfsPath)?.Plain;
                    byte[] start = was != null ? Unpack(studio, was, e.RomfsPath) : game ?? now;
                    byte[]? back = e.Kind == "pack" ? PackBack(now, e, game) : LinkCapModel.PutCapBack(now, start);
                    if (back == null) Back(e.RomfsPath, null); else written.Add(session.Write(e.RomfsPath, back));
                    said.Add($"{Path.GetFileName(e.RomfsPath)} was changed since: only the cap went back, the rest stays.");
                }
            }
            rec.Files.Remove(e);
            Save(mod.Root, rec);
            if (keep != null) try { File.Delete(keep); } catch (IOException) { }
        }
        if (rec.Files.Count == 0) try { Directory.Delete(Store(mod.Root), recursive: true); } catch (IOException) { }
        said.Add($"{wearer.Words} wears the game's cap again in “{mod.Name}”.");
        return new Result(written, said);

        void Back(string path, byte[]? was)
        {
            if (was != null) written.Add(session.WriteRaw(path, was));
            else if (session.Remove(path) is { } w) written.Add(w);
        }
    }

    static byte[] Unpack(Studio studio, byte[] raw, string rel) => Restbl.GameData.IsZstd(raw) ? studio.Game.Decompress(raw, rel) : raw;

    /// A pack without what <see cref="EditPack"/> added; null when nothing is left that the game's own hasn't.
    static byte[]? PackBack(byte[] plain, Entry e, byte[]? game)
    {
        var files = GameSarc.Read(plain);
        var template = new Dictionary<string, byte[]>(files, StringComparer.Ordinal);
        string key = ResourcePaths.ActorParamMember(e.Actor!);
        var gameFiles = game != null ? GameSarc.Read(game) : null;
        if (ActorPacks.Doc(files, key) is { } doc && doc.GetValueOrDefault("Components") is Dictionary<string, object?> comps &&
            comps.GetValueOrDefault("PhysicsRef") as string == ResourcePaths.PackRef($"Component/Physics/{e.Actor}{Tag}.engine__component__PhysicsParam.bgyml"))
        {
            if (e.PhysicsRef != null) comps["PhysicsRef"] = e.PhysicsRef; else comps.Remove("PhysicsRef");
            ActorPacks.Put(files, key, doc, template);
            // the same settings as the game's: its own bytes
            if (gameFiles != null && gameFiles.TryGetValue(key, out var own) && JsonSerializer.Serialize(ActorPacks.Doc(gameFiles, key)) == JsonSerializer.Serialize(doc)) files[key] = own;
            foreach (var m in e.Members) files.Remove(m);
        }
        bool same = gameFiles != null && gameFiles.Count == files.Count && files.All(kv => gameFiles.TryGetValue(kv.Key, out var g) && g.AsSpan().SequenceEqual(kv.Value));
        return same ? null : ActorPacks.WriteSarc(plain, files);
    }
}
