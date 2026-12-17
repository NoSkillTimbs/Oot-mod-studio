using System.Numerics;
using OotModStudio.Catalog;
using OotModStudio.Mods;
using static OotModStudio.Catalog.ActorPacks;   // Doc, Merged, Put, Clone

namespace OotModStudio.Import.Swap;

/// The Goron and Zora tunics for a model imported onto the adult player, by the player swap's rule
/// (<see cref="ModelSwap"/>, PlanPlayerPack):
///  * the game draws a worn Goron or Zora tunic as its own actor (Armor_Adult_Goron / _Zora: its ModelInfo names the
///    model, bound bone for bone to the player) and hides the player's material groups its ArmorParam lists (G_Body,
///    G_Angin, G_Angin_Acs, G_Vest, G_Leater_Upper, G_Feather), which the player's EquipmentUserParam defines. An
///    imported body's materials are in none of those groups, so Link's Goron tunic was drawn over it (seen in a screenshot);
///  * so, as the swap does: every material of the imported model goes into G_Body (the tunics hide the body), and each
///    tunic's ModelInfo names a model of the import's own. An N64 play-as model whose outfit takes the worn tunic's
///    colour (its combiner reads the environment colour) gets that outfit baked in each tunic's colour (Goron red
///    100,20,0, Zora blue 0,60,100 by default; the play-as mod's own with <see cref="Source.N64.PlayAsMod.OptionWords"/>):
///    Model/&lt;project&gt;.&lt;fmdb&gt;_Goron.bfres.zs, the same file renamed with its outfit textures pointing at recoloured
///    copies (Tex/&lt;name&gt;_Goron_Alb.bntx.zs). Any other import (a GLB, or an N64 model without tunic parts) shows its
///    own model unchanged in all three tunics (the tunics' ModelInfo name the imported model itself).
/// Gauntlets and boots keep the game's models (their own actors, not hidden by this).
public static class ImportTunics
{
    public static readonly string[] Armors = ["Armor_Adult_Goron", "Armor_Adult_Zora"];
    public const string BodyGroup = "G_Body";

    public sealed class Output
    {
        public List<(string RomfsPath, byte[] Plain)> Files { get; } = [];
        public List<string> Notes { get; } = [];
        public List<string> Warnings { get; } = [];
    }

    /// A tunic's outfit picked by the user, as a game model of its own (<see cref="Outfits"/>). Made is the tunic it was first
    /// made for: two tunics with one outfit share its files.
    public sealed record Outfit(string Made, string Name, byte[] Bfres, IReadOnlyDictionary<string, byte[]> Textures);

    /// <param name="outfits">the outfits picked for tunics ("Goron", "Zora"); a tunic without one is made from the model itself</param>
    /// <param name="builtBfres">the imported model as written (plain)</param>
    /// <param name="read">a romfs file as the mod has it, else the game's (plain), or null</param>
    /// <param name="variantImages">an N64 play-as model's outfit images in a tunic's colour, by the file material index
    /// (null: the source has none, the tunics show the model itself)</param>
    /// <param name="rebuild">the build's writer run again with some base colour textures under other names (old -> new)
    /// and only these textures to encode: the model and its textures (romfs path -> plain). An imported model's new
    /// texture names aren't in a pool BfresNames can repoint, so a tunic model is written, not renamed.</param>
    /// <param name="modelPath">the imported model's romfs path when it isn't the target's (an import written like a player
    /// swap: Model/Player_Adult.Player_Import_Adult.bfres.zs); null: <paramref name="plan"/>'s target path</param>
    public static Output Make(ImportPlan plan, byte[] builtBfres, Func<string, byte[]?> read,
                              Func<Vector3, Dictionary<int, Materials.RgbaImage>?>? variantImages, (Vector3 Goron, Vector3 Zora) colours,
                              Func<IReadOnlyDictionary<string, string>, List<Materials.TextureWrite>, (byte[] Bfres, IReadOnlyDictionary<string, byte[]> Textures)>? rebuild = null,
                              string? modelPath = null, IReadOnlyDictionary<string, Outfit>? outfits = null)
    {
        var res = new Output();
        if (plan.TargetName != "Player_Adult") return res;
        var parts = Path.GetFileName(modelPath ?? plan.RomfsPath).Split('.');
        string project = parts[0], fmdb = modelPath != null && parts.Length > 2 ? parts[1] : plan.TargetName;
        var model = Preview.ResLoader.Load(builtBfres).Models[0];
        var materials = model.Materials.Select(m => m.Name).ToList();

        // 1) the tunic models (N64 outfit recoloured), else the model itself
        var fmdbOf = new Dictionary<string, string>(StringComparer.Ordinal);
        var materialsOf = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        foreach (var armor in Armors)
        {
            string variant = armor[(armor.LastIndexOf('_') + 1)..];
            if (outfits?.GetValueOrDefault(variant) is { } outfit)
            {
                string own = $"{fmdb}_{outfit.Made}", path = ResourcePaths.Model(project, own);
                if (res.Files.All(f => f.RomfsPath != path))
                {
                    foreach (var (rel, tex) in outfit.Textures) res.Files.Add((rel, tex));
                    res.Files.Add((path, BfresNames.Rename(outfit.Bfres, $"{project}.{own}", own)));
                }
                fmdbOf[armor] = own;
                materialsOf[armor] = Preview.ResLoader.Load(outfit.Bfres).Models[0].Materials.Select(m => m.Name).ToList();
                res.Notes.Add($"{variant} tunic: {path}, the outfit {outfit.Name}");
                continue;
            }
            var colour = variant == "Goron" ? colours.Goron : colours.Zora;
            var images = rebuild == null ? null : variantImages?.Invoke(colour);
            var renames = new Dictionary<string, string>(StringComparer.Ordinal);
            var writes = new List<Materials.TextureWrite>();
            if (images is { Count: > 0 })
                foreach (var (mi, img) in images)
                    foreach (var r in plan.Materials.Materials.Where(r => r.FileMaterial == mi && !r.UseGameMaterial))
                        foreach (var s in r.Slots.Where(s => s.Source == Materials.SlotSource.BaseColour && s.TextureName != null))
                        {
                            if (renames.ContainsKey(s.TextureName!)) continue;
                            string name = s.TextureName!.EndsWith("_Alb", StringComparison.Ordinal) ? s.TextureName[..^4] + $"_{variant}_Alb" : s.TextureName + "_" + variant;
                            renames[s.TextureName] = name;
                            writes.Add(new Materials.TextureWrite(name, img, null, null, true, Alpha: r.Transparency, Cutoff: r.Cutoff));   // a cut-out outfit keeps its coverage in the mips
                        }
            if (renames.Count == 0) { fmdbOf[armor] = fmdb; continue; }
            string tf = $"{fmdb}_{variant}";
            var (bfres, textures) = rebuild!(renames, writes);
            foreach (var (rel, tex) in textures) res.Files.Add((rel, tex));
            res.Files.Add((ResourcePaths.Model(project, tf), BfresNames.Rename(bfres, $"{project}.{tf}", tf)));
            fmdbOf[armor] = tf;
            res.Notes.Add($"{variant} tunic: {ResourcePaths.Model(project, tf)}, the model with its outfit ({renames.Count} texture(s)) in the {variant} tunic's colour #{Source.N64.PlayAsMod.Hex(colour)}");
        }
        if (fmdbOf.Values.All(f => f == fmdb)) res.Notes.Add("Goron and Zora tunics: the model has no tunic-coloured outfit, so all three tunics show it as it is (the game's tunic models aren't drawn over it)");

        // 2) each tunic's ModelInfo names that model
        foreach (var armor in Armors)
        {
            string path = ResourcePaths.ActorPack(armor);
            if (read(path) is not { } plain) { res.Warnings.Add($"{path} not found: the {armor} keeps Link's model"); continue; }
            var files = Containers.GameSarc.Read(plain);
            var ac = Merged(files, ResourcePaths.ActorParamMember(armor))?["Components"] as Dictionary<string, object?>;
            if (ac?.GetValueOrDefault("ModelInfoRef") is not string mr) { res.Warnings.Add($"{armor}: no ModelInfo"); continue; }
            string member = ResourcePaths.Member(mr);
            var doc = Clone(Doc(files, member)!);
            doc["FmdbName"] = fmdbOf[armor]; doc["ModelProjectName"] = project;
            var outFiles = new Dictionary<string, byte[]>(files, StringComparer.Ordinal);
            Put(outFiles, member, doc, files);
            res.Files.Add((path, WriteSarc(plain, outFiles)));
        }

        // 3) the player's (and the inventory player's) G_Body takes the imported model's materials: each one in no group
        // that both tunics hide (their ArmorParam's HideMaterialGroupNameList), and none the game's groups for gloves and
        // boots hold (G_Glove / G_Boots: hidden by the gauntlets and boots, not by the tunics). As on Link (the game's
        // G_Body is Mt_Inner alone), a worn tunic leaves the body's hands and feet drawn and its copy hides its own
        // (G_<Tunic>_Glove / _Boots, step 4): in game (an import in the Goron/Zora tunic) the tunic copy's glove
        // and boot groups are hidden whenever a tunic is worn, so a body that hid them too lost its boots and shins
        var tunicHides = TunicHiddenGroups(read);
        foreach (var actor in new[] { "Player_Adult", "PouchPlayer_Adult" })
        {
            string path = ResourcePaths.ActorPack(actor);
            if (read(path) is not { } plain) { res.Warnings.Add($"{path} not found: its tunics don't hide the imported body"); continue; }
            var files = Containers.GameSarc.Read(plain);
            var outFiles = new Dictionary<string, byte[]>(files, StringComparer.Ordinal);
            int changed = 0;
            foreach (var member in files.Keys.Where(k => k.StartsWith("Component/EquipmentUserParam/", StringComparison.Ordinal)).ToList())
            {
                if (Doc(files, member) is not { } d || d.GetValueOrDefault("HiddenMaterialGroupList") is not List<object?> list) continue;
                d = Clone(d); list = (List<object?>)d["HiddenMaterialGroupList"]!;
                var grouped = list.OfType<Dictionary<string, object?>>().Where(g => g.GetValueOrDefault("GroupName") is string gn && tunicHides.Contains(gn))
                                  .SelectMany(g => g.GetValueOrDefault("MaterialNameList") as List<object?> ?? []).OfType<string>().ToHashSet(StringComparer.Ordinal);
                var handsAndFeet = HandsAndFeet(list);
                grouped.UnionWith(handsAndFeet);
                var body = list.OfType<Dictionary<string, object?>>().FirstOrDefault(g => g.GetValueOrDefault("GroupName") as string == BodyGroup);
                if (body == null) { body = new Dictionary<string, object?>(StringComparer.Ordinal) { ["GroupName"] = BodyGroup, ["MaterialNameList"] = new List<object?>() }; list.Insert(0, body); }
                var names = body.GetValueOrDefault("MaterialNameList") as List<object?> ?? [];
                names.RemoveAll(n => n is string x && handsAndFeet.Contains(x));
                foreach (var m in materials) if (!grouped.Contains(m) && !names.OfType<string>().Contains(m)) names.Add(m);
                body["MaterialNameList"] = names;
                Put(outFiles, member, d, files);
                changed++;
            }
            if (changed > 0) res.Files.Add((path, WriteSarc(plain, outFiles)));
        }
        // 4) each tunic whose model is the import hides exactly the body's gloves and boots on its copy: its
        // G_<Tunic>_Glove / _Boots hold the player's G_Glove / G_Boots materials the model has (nothing drawn twice under
        // a tunic, nothing missing); names already listed (the clip fix's split materials) stay
        var (gloves, boots) = PlayerHandsAndFeet(read);
        foreach (var armor in Armors)
        {
            string path = ResourcePaths.ActorPack(armor);
            var done = res.Files.FindIndex(f => f.RomfsPath == path);
            var plain = done >= 0 ? res.Files[done].Plain : read(path);
            if (plain == null) continue;
            var files = Containers.GameSarc.Read(plain);
            if (Merged(files, ResourcePaths.ActorParamMember(armor))?["Components"] is not Dictionary<string, object?> ac || ac.GetValueOrDefault("ArmorRef") is not string ar) continue;
            string member = ResourcePaths.Member(ar), variant = armor[(armor.LastIndexOf('_') + 1)..];
            var d = Clone(Merged(files, member) ?? new Dictionary<string, object?>(StringComparer.Ordinal));
            if (d.GetValueOrDefault("HiddenMaterialGroupList") is not List<object?> list) d["HiddenMaterialGroupList"] = list = [];
            foreach (var (group, want) in new[] { ($"G_{variant}_Glove", gloves), ($"G_{variant}_Boots", boots) })
            {
                var g = list.OfType<Dictionary<string, object?>>().FirstOrDefault(x => x.GetValueOrDefault("GroupName") as string == group);
                if (g == null) list.Add(g = new Dictionary<string, object?>(StringComparer.Ordinal) { ["GroupName"] = group });
                // added to, never cut: the clip fix's split materials (ClipFix.Groups) are in these groups too
                var names = g.GetValueOrDefault("MaterialNameList") as List<object?> ?? [];
                foreach (var m in materialsOf.GetValueOrDefault(armor, materials)) if (want.Contains(m) && !names.OfType<string>().Contains(m)) names.Add(m);
                g["MaterialNameList"] = names;
            }
            var outFiles = new Dictionary<string, byte[]>(files, StringComparer.Ordinal);
            Put(outFiles, member, d, files);
            var bytes = WriteSarc(plain, outFiles);
            if (done >= 0) res.Files[done] = (path, bytes); else res.Files.Add((path, bytes));
        }
        res.Notes.Add($"tunics: the player's {BodyGroup} lists the imported model's {materials.Count} material(s), so a worn Goron or Zora tunic hides the body and draws {string.Join(" / ", Armors.Select(a => fmdbOf.GetValueOrDefault(a, fmdb)))} instead of Link's tunic");
        return res;
    }

    /// The game's groups for gloves and boots in an EquipmentUserParam's HiddenMaterialGroupList (G_Glove, G_Boots).
    internal static HashSet<string> HandsAndFeet(List<object?> list) =>
        list.OfType<Dictionary<string, object?>>().Where(g => g.GetValueOrDefault("GroupName") is "G_Glove" or "G_Boots")
            .SelectMany(g => g.GetValueOrDefault("MaterialNameList") as List<object?> ?? []).OfType<string>().ToHashSet(StringComparer.Ordinal);

    /// The player's G_Glove and G_Boots materials (Player_Adult's EquipmentUserParam, through <paramref name="read"/>);
    /// the game's when it can't be read.
    internal static (HashSet<string> Gloves, HashSet<string> Boots) PlayerHandsAndFeet(Func<string, byte[]?> read)
    {
        HashSet<string> gl = new(StringComparer.Ordinal), bo = new(StringComparer.Ordinal);
        try
        {
            if (read(ResourcePaths.ActorPack("Player_Adult")) is { } plain)
            {
                var files = Containers.GameSarc.Read(plain);
                foreach (var k in files.Keys.Where(k => k.StartsWith("Component/EquipmentUserParam/", StringComparison.Ordinal)))
                    if (Doc(files, k)?.GetValueOrDefault("HiddenMaterialGroupList") is List<object?> list)
                        foreach (var g in list.OfType<Dictionary<string, object?>>())
                        {
                            var into = g.GetValueOrDefault("GroupName") switch { "G_Glove" => gl, "G_Boots" => bo, _ => null };
                            if (into != null) into.UnionWith((g.GetValueOrDefault("MaterialNameList") as List<object?> ?? []).OfType<string>());
                        }
            }
        }
        catch (Exception e) when (e is InvalidDataException or IOException or ArgumentException or IndexOutOfRangeException) { }
        if (gl.Count == 0) gl.UnionWith(["Mt_Glove", "Mt_Glove_Metal"]);
        if (bo.Count == 0) bo.UnionWith(["Mt_Boots", "Mt_Boots_Far", "Mt_Boots_Metal", "Mt_Boots_Far_AlphaMask"]);
        return (gl, bo);
    }

    /// The player's material groups that both tunics hide while worn (each tunic's ArmorParam HideMaterialGroupNameList,
    /// read through <paramref name="read"/>); G_Body at least, and the game's list when a tunic's can't be read.
    internal static HashSet<string> TunicHiddenGroups(Func<string, byte[]?> read)
    {
        HashSet<string>? both = null;
        foreach (var armor in Armors)
        {
            HashSet<string>? mine = null;
            try
            {
                if (read(ResourcePaths.ActorPack(armor)) is { } plain)
                {
                    var files = Containers.GameSarc.Read(plain);
                    if (Merged(files, ResourcePaths.ActorParamMember(armor))?["Components"] is Dictionary<string, object?> ac && ac.GetValueOrDefault("ArmorRef") is string ar
                        && Merged(files, ResourcePaths.Member(ar))?.GetValueOrDefault("HideMaterialGroupNameList") is List<object?> l)
                        mine = l.OfType<string>().ToHashSet(StringComparer.Ordinal);
                }
            }
            catch (Exception e) when (e is InvalidDataException or IOException or ArgumentException or IndexOutOfRangeException) { }
            mine ??= ["G_Body", "G_Angin", "G_Angin_Acs", "G_Vest", "G_Leater_Upper", "G_Feather"];
            if (both == null) both = mine; else both.IntersectWith(mine);
        }
        both ??= [];
        both.Add(BodyGroup);
        return both;
    }

    /// An N64 play-as source's outfit images in another tunic colour: the source read again with that colour, and the
    /// materials whose image changed (by index). Null when the source isn't an N64 model or nothing takes the colour.
    public static Func<Vector3, Dictionary<int, Materials.RgbaImage>?>? N64Variants(ImportPlan plan)
    {
        if (!plan.Source.FromN64 || !File.Exists(plan.Source.File) || !Source.N64.ZobjReader.IsZobj(plan.Source.File)) return null;
        var mine = plan.Source.Materials;
        return colour =>
        {
            var other = Source.N64.ZobjReader.Load(plan.Source.File, null, plan.PlayAsColours, colour).Materials;
            if (other.Count != mine.Count) return null;
            var res = new Dictionary<int, Materials.RgbaImage>();
            for (int i = 0; i < mine.Count; i++)
            {
                if (mine[i].Name != other[i].Name || mine[i].EmbeddedAlbedo is not { } a || other[i].EmbeddedAlbedo is not { } b) continue;
                if (a.W == b.W && a.H == b.H && a.Rgba.AsSpan().SequenceEqual(b.Rgba)) continue;
                var img = new Materials.RgbaImage(b.W, b.H, b.Rgba);
                var tint = mine[i].BaseColor;
                res[i] = Materials.ColourMath.IsUnset(tint) ? img : Materials.ColourMath.Tint(img, tint);
            }
            return res.Count > 0 ? res : null;
        };
    }
}
