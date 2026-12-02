using OotModStudio.Export.N64;

namespace OotModStudio.Games;

/// N64 Ocarina of Time / Majora's Mask, as played on the PC ports and recompilations:
///  - Ship of Harkinian (OoT) / 2 Ship 2 Harkinian (MM): resource archives (.o2r ZIP, .otr MPQ) in the port's mods folder;
///  - Zelda64Recomp (MM) with PlayerModelManager + its filesystem addon: ModLoader64 "playas" .zobj files in
///    mod_data/yazmt_z64_playermodelmanager/models (OoT-layout adult/child models work there too);
///  - ModLoader64 / Z64Online (OoT/MM on an emulator): the same .zobj, loaded through Z64Online's custom model option.
public sealed class N64Mode(GameId game) : GameMode
{
    public override string Id => game == GameId.OcarinaOfTime ? "n64-oot" : "n64-mm";
    public override string Title => game == GameId.OcarinaOfTime ? "Ocarina of Time (N64: Ship of Harkinian, ModLoader64)" : "Majora's Mask (N64: Zelda64Recomp, 2 Ship 2 Harkinian, ModLoader64)";
    public override GameId Game => game;
    public override Platform Platform => Platform.N64;
    public override string Description => game == GameId.OcarinaOfTime
        ? "Link replacements for the N64 game: .o2r/.otr resource packs for Ship of Harkinian (ModLoader64 playas .zobj files can be imported; exporting them is turned off until further notice)."
        : "Link replacements for Majora's Mask: playas .zobj files can be imported (exporting them is turned off until further notice), .o2r/.otr packs for 2 Ship 2 Harkinian.";

    public override IReadOnlyList<ModFormat> Formats { get; } =
    [
        new(".zobj", "ModLoader64 playas object (import only: exporting to N64 play-as is turned off until further notice)", true, false),
        new(".o2r", game == GameId.OcarinaOfTime ? "Ship of Harkinian resource pack (ZIP)" : "2 Ship 2 Harkinian resource pack (ZIP)", true, true),
        new(".otr", "resource pack (MPQ, older ports)", true, true),
        new(".fbx .gltf .glb .obj .dae .blend", "3D files (import)", true, false),
        new(".bfres.zs", "Switch game models (import as a source, with the Switch dump set)", true, false),
    ];

    public override IReadOnlyList<FeatureSupport> Features => game == GameId.OcarinaOfTime ? OotFeatures : MmFeatures;

    static readonly FeatureSupport[] Common =
    [
        new(Feature.ModelImport, Support.Full, "any 3D file or game model, fitted onto Link's 21-limb skeleton and reduced to the N64 budget"),
        new(Feature.ModelExport, Support.Partial, "Ship of Harkinian / 2 Ship 2 Harkinian packs (F3DEX2 display lists per limb); the play-as .zobj export is turned off until further notice"),
        new(Feature.Textures, Support.Partial, "base colour only, converted to RGBA16/RGBA32/CI8/CI4/I8/IA8 at most 4 KB each (64x32 RGBA16, 64x64 CI4); no normal maps, detail maps or per-pixel shading"),
        new(Feature.Preview, Support.Partial, "the written file read back by the N64 importer, in Link's standing pose"),
        new(Feature.GameAnimations, Support.No, "N64 animations (link_animetion) aren't read yet; the preview shows the rest pose"),
        new(Feature.ModelSwap, Support.Partial, "a Switch character (game model source) or an N64/SoH model can go onto Link; NPC skeletons aren't targets"),
        new(Feature.Voice, Support.No, "N64 voices are audio-bank samples, not handled"),
        new(Feature.ClothPhysics, Support.No, "the N64 has no cloth bones: hair and cloth follow their nearest limb"),
        new(Feature.FaceExpressions, Support.No, "N64 faces are eye/mouth texture swaps (segments 08/09), not bones; imported faces are static"),
        new(Feature.Lods, Support.Partial, "near and far display lists are the same (one detail level)"),
        new(Feature.Restbl, Support.No, "not needed on N64"),
        new(Feature.ModLibrary, Support.Full, "per-mode library (mod.json + built files)"),
    ];

    static readonly FeatureSupport[] OotFeatures =
    [
        .. Common,
        new(Feature.Install, Support.Partial, "Ship of Harkinian mods folder; ModLoader64 takes the .zobj through Z64Online's model menu (copy only)"),
        new(Feature.Characters, Support.Partial, "Adult Link and Young Link"),
        new(Feature.Equipment, Support.Partial, "swords, shields and items stay vanilla in SoH (hands holding items keep the vanilla hand unless chosen); the play-as .zobj export is turned off"),
    ];

    static readonly FeatureSupport[] MmFeatures =
    [
        .. Common,
        new(Feature.Install, Support.Partial, "Zelda64Recomp PlayerModelManager models folder, 2 Ship 2 Harkinian mods folder"),
        new(Feature.Characters, Support.Partial, "human-form Link (MM layout); adult/young Link in the OoT layout for PlayerModelManager; masks/forms not targets"),
        new(Feature.Equipment, Support.Partial, "equipment stays vanilla (PlayerModelManager keeps its own equipment menu)"),
    ];

    public override IReadOnlyList<ModeCharacter> Characters => game == GameId.OcarinaOfTime
        ? [new("adult", N64Character.OotAdult.Name, "object_link_boy: SoH gLinkAdultSkel, ML64 adult playas"),
           new("child", N64Character.OotChild.Name, "object_link_child: SoH gLinkChildSkel, ML64 child playas")]
        : [new("mm", N64Character.MmHuman.Name, "object_link_child: 2Ship gLinkHumanSkel, PlayerModelManager human"),
           new("adult", N64Character.OotAdult.Name + " in MM", "OoT adult playas layout (PlayerModelManager only)"),
           new("child", N64Character.OotChild.Name + " in MM", "OoT child playas layout (PlayerModelManager only)")];

    public static string RecompRoot => Path.Combine(GameModes.LocalAppData, "Zelda64Recompiled");
    public static string RecompModelsFolder => Path.Combine(RecompRoot, "mod_data", "yazmt_z64_playermodelmanager", "models");

    public override IEnumerable<InstallTarget> DetectTargets()
    {
        if (game == GameId.OcarinaOfTime)
        {
            foreach (var dir in GameModes.FindExeFolders(["soh.exe"]))
                yield return new InstallTarget("Ship of Harkinian", TargetKind.ShipMods, Path.Combine(dir, "mods"), true, "mods/<mod>/<pack>.o2r");
        }
        else
        {
            yield return new InstallTarget("Zelda64Recomp (PlayerModelManager)", TargetKind.RecompPlayerModels, RecompModelsFolder, Directory.Exists(RecompRoot),
                                           "mod_data/yazmt_z64_playermodelmanager/models/<mod>/<model>.zobj (needs the PlayerModelManager and filesystem addon mods)");
            // portable installs (portable.txt next to the exe) keep their user data beside it
            foreach (var dir in GameModes.FindExeFolders(["Zelda64Recompiled.exe"]))
                if (File.Exists(Path.Combine(dir, "portable.txt")))
                    yield return new InstallTarget("Zelda64Recomp portable (PlayerModelManager)", TargetKind.RecompPlayerModels,
                                                   Path.Combine(dir, "mod_data", "yazmt_z64_playermodelmanager", "models"), true, "portable install: models beside the exe");
                else if (!Directory.Exists(RecompRoot))
                    yield return new InstallTarget($"Zelda64Recomp at {dir} (not started with mods yet)", TargetKind.RecompPlayerModels, RecompModelsFolder, false,
                                                   "the recomp keeps user data in %LOCALAPPDATA%\\Zelda64Recompiled; run it once and add PlayerModelManager");
            foreach (var dir in GameModes.FindExeFolders(["2ship.exe"]))
                yield return new InstallTarget("2 Ship 2 Harkinian", TargetKind.ShipMods, Path.Combine(dir, "mods"), true, "mods/<mod>/<pack>.o2r");
        }
        var ml = Path.Combine(GameModes.AppData, "modloader64-gui");
        if (Directory.Exists(ml)) yield return new InstallTarget("ModLoader64 (Z64Online)", TargetKind.ModLoader64, ml, true, "load the .zobj from Z64Online's custom model menu");
    }

    public override string? InstallPath(InstallTarget target, string modName, string fileName)
    {
        string ext = Path.GetExtension(fileName).ToLowerInvariant();
        string safe = Mods.ModLibrary.SafeName(modName);
        return target.Kind switch
        {
            TargetKind.ShipMods when ext is ".o2r" or ".otr" => Path.Combine(target.Folder, safe, fileName),
            TargetKind.RecompPlayerModels when ext == ".zobj" => Path.Combine(target.Folder, safe, fileName),
            _ => null,
        };
    }
}
