using System.Collections.Concurrent;
using OotModStudio.Catalog;
using OotModStudio.Containers;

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


    static string Pretty(string model) => model.Split('_').Where(p => p.Length > 2 && p is not ("Npc" or "Hylia" or "Child" or "Adult" or "Zora" or "Goron" or "Kokiri")).FirstOrDefault() ?? model;

    static ushort Version(byte[] byml) => (ushort)(byml[2] | byml[3] << 8);

    public static string ClothParamFile(string model) => $"Phive/ClothParam/{model}.phive__ClothParam.bgyml";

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
