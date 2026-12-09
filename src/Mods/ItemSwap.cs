using OotModStudio.Preview;
using OotModStudio.Restbl;
using Syroot.NintenTools.NSW.Bfres;

namespace OotModStudio.Mods;

public enum SwapSeverity { Info, Warning, Problem }

public sealed record SwapNote(SwapSeverity Severity, string Text);

/// Replacing an item/weapon/equipment model with a game model file (.bfres), e.g. one saved from Switch Toolbox (repaired: ToolboxRepair).
/// The new file is checked against the vanilla one, then stored in a library mod at the vanilla romfs path.
public static class ItemSwap
{
    public static List<SwapNote> Check(byte[] vanillaPlain, byte[] newPlain, Func<string, bool>? textureExists = null)
    {
        var notes = new List<SwapNote>();
        ResFile van, mod;
        try { van = ResLoader.Load(vanillaPlain); } catch (Exception e) { notes.Add(new(SwapSeverity.Problem, "The vanilla file could not be read: " + e.Message)); return notes; }
        try { mod = ResLoader.Load(newPlain); } catch (Exception e) { notes.Add(new(SwapSeverity.Problem, "The new file is not a readable BFRES: " + e.Message)); return notes; }
        if (mod.Models.Count == 0) { notes.Add(new(SwapSeverity.Problem, "The new file has no model in it.")); return notes; }
        var vm = van.Models[0]; var mm = mod.Models[0];

        var vb = vm.Skeleton.Bones.Select(b => b.Name).ToList();
        var mb = mm.Skeleton.Bones.Select(b => b.Name).ToList();
        var missing = vb.Except(mb).ToList();
        var extra = mb.Except(vb).ToList();
        if (missing.Count > 0)
            notes.Add(new(SwapSeverity.Problem, $"{missing.Count} bone(s) of the original are missing ({string.Join(", ", missing.Take(6))}{(missing.Count > 6 ? ", …" : "")}). " +
                                                 "The game animates and attaches the item through these bones, so it may be invisible, frozen or detached."));
        if (extra.Count > 0) notes.Add(new(SwapSeverity.Info, $"{extra.Count} extra bone(s) the game doesn't know about ({string.Join(", ", extra.Take(6))}); they stay in their rest pose."));
        if (missing.Count == 0 && !vb.SequenceEqual(mb)) notes.Add(new(SwapSeverity.Info, "The bones are the same but in a different order; animations bind by name, so this is usually fine."));
        if (missing.Count == 0 && extra.Count == 0) notes.Add(new(SwapSeverity.Info, $"Skeleton matches the original ({vb.Count} bones)."));

        int vTris = Tris(vm), mTris = Tris(mm);
        notes.Add(new(mTris > vTris * 2 ? SwapSeverity.Warning : SwapSeverity.Info,
            $"LOD0 triangles: {mTris:N0} (original {vTris:N0}){(mTris > vTris * 2 ? " — more than twice the original; fine for an item, but watch busy scenes." : "")}"));
        var lodless = mm.Shapes.Where(s => s.Meshes.Count < 2).Select(s => s.Name).ToList();
        if (lodless.Count > 0 && vm.Shapes.All(s => s.Meshes.Count >= 2))
            notes.Add(new(SwapSeverity.Warning, $"{lodless.Count} mesh(es) have no LODs ({string.Join(", ", lodless.Take(4))}); the full mesh is drawn at every distance."));

        var embedded = mod.ExternalFiles?.Count(f => f.Data?.Length > 4 && f.Data[0] == 'B' && f.Data[1] == 'N' && f.Data[2] == 'T' && f.Data[3] == 'X') ?? 0;
        if (embedded > 0) notes.Add(new(SwapSeverity.Info, "Textures are embedded in the file (Switch Toolbox style)."));
        if (textureExists != null && embedded == 0)
        {
            var refs = mm.Materials.SelectMany(m => m.TextureRefs ?? []).Distinct().ToList();
            var absent = refs.Where(r => !textureExists("Tex/" + r + ".bntx.zs")).ToList();
            if (absent.Count > 0) notes.Add(new(SwapSeverity.Warning, $"{absent.Count} texture(s) aren't in the game or the file ({string.Join(", ", absent.Take(4))}); add them as Tex/<name>.bntx.zs in the mod."));
        }
        if (mod.VersionMajor2 != van.VersionMajor2) notes.Add(new(SwapSeverity.Problem, $"BFRES version {mod.VersionMajor2} differs from the game's {van.VersionMajor2}."));
        // what else is known to break a custom model in game (Apply rebuilds what a rebuild fixes)
        foreach (var h in Import.Write.ModelHealth.Check(newPlain, vanillaPlain))
            notes.Add(new(h.Severity, h.FixedByRebuild ? h.Text.Replace("Rebuilding the model in the game's layout gives them a count the game uses.", "It is repaired when added, so the game draws them correctly.") : h.Text));
        return notes;

        static int Tris(Model m) => m.Shapes.Sum(s => s.Meshes.Count > 0 ? (int)s.Meshes[0].IndexCount / 3 : 0);
    }

    /// Puts the replacement into a library mod at the vanilla path (compressed with the game dictionary).
    /// Returns the files written. A ".bfres.mc" mesh-codec twin of the vanilla model is reported, because the game may load it instead.
    public static List<string> Apply(ModLibrary lib, string modName, string vanillaRomfsPath, string newFile, GameData game, VanillaStore? vanilla, List<SwapNote> notes)
    {
        var mod = lib.Mods.FirstOrDefault(m => m.Name.Equals(ModLibrary.SafeName(modName), StringComparison.OrdinalIgnoreCase)) ?? lib.Create(modName);
        byte[] data = File.ReadAllBytes(newFile);
        bool compressed = data.Length > 4 && data[0] == 0x28 && data[1] == 0xB5 && data[2] == 0x2F && data[3] == 0xFD;
        byte[] plain = compressed ? game.Decompress(data, vanillaRomfsPath) : data;
        // a model saved in Switch Toolbox's layout renders smeared in game: rebuilt in the game's own layout, as the mod
        // inspector does for packages
        // so is one whose parts use a material with a weight count the game never draws it with (an imported body glowed
        // white): the rebuild gives them one the game uses (Import.Write.ModelHealth)
        bool isModel = ToolboxRepair.IsModelPath(vanillaRomfsPath);
        // a Switch Toolbox file: repaired by the one helper every entry point uses; its line is shown by the caller
        var repair = ToolboxRepair.RepairPlain(plain, vanillaRomfsPath, () => vanilla?.Read(vanillaRomfsPath) is { } v ? game.Decompress(v, vanillaRomfsPath) : null);
        bool toolbox = repair.WasToolbox;
        if (repair.Line != null)
        {
            plain = repair.Plain;
            notes.Add(new(repair.Repaired ? SwapSeverity.Info : SwapSeverity.Warning, repair.Line));
            foreach (var w in repair.Warnings.Take(4)) notes.Add(new(SwapSeverity.Info, w));
        }
        bool inputs = isModel && !toolbox && vanilla?.Read(vanillaRomfsPath) is { } vr0 && Import.Write.ModelHealth.NeedsRebuild(plain, game.Decompress(vr0, vanillaRomfsPath));
        if (inputs && vanilla?.Read(vanillaRomfsPath) is { } vanRaw)
        {
            try
            {
                var warnings = new List<string>();
                var req = Import.Write.BfresRelayout.Request(game.Decompress(vanRaw, vanillaRomfsPath), plain, vanillaRomfsPath, warnings);
                plain = new Import.Write.BfresBuilder().Build(req).Bfres;
                notes.Add(new(SwapSeverity.Info, "Some parts used a material with a bone-weight count the game never draws it with (they can draw wrong, e.g. glowing white); repaired so the game draws them correctly."));
                foreach (var w in warnings.Take(4)) notes.Add(new(SwapSeverity.Info, w));
            }
            catch (Exception e) { notes.Add(new(SwapSeverity.Warning, $"The file has parts with bone-weight counts the game never draws their material with and couldn't be repaired ({e.Message}).")); }
        }
        string dest = Path.Combine(mod.Romfs, vanillaRomfsPath.Replace('/', Path.DirectorySeparatorChar));
        Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
        if (Backups.Save(dest) is { } backup) notes.Add(new(SwapSeverity.Info, $"The mod's previous version was backed up ({backup})."));
        File.WriteAllBytes(dest, vanillaRomfsPath.EndsWith(".zs", StringComparison.OrdinalIgnoreCase) ? game.Compress(plain, vanillaRomfsPath) : plain);
        var written = new List<string> { dest };
        string mcTwin = vanillaRomfsPath.EndsWith(".bfres.zs", StringComparison.OrdinalIgnoreCase) ? vanillaRomfsPath[..^3] + ".mc" : "";
        if (mcTwin.Length > 0 && vanilla?.Exists(mcTwin) == true)
            notes.Add(new(SwapSeverity.Warning, $"The game also ships {mcTwin} (mesh-codec version of the same model). If the item still looks vanilla in-game, the game is loading that one."));
        mod.Info.Pieces[vanillaRomfsPath] = Path.GetFileName(newFile);
        mod.SaveInfo();
        return written;
    }
}
