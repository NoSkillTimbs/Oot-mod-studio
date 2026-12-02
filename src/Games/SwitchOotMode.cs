using OotModStudio.Mods;

namespace OotModStudio.Games;

/// The Switch 2 Ocarina of Time remake: today's behaviour, unchanged. This mode only describes it; the work is done by
/// the existing code (Mods.ModLibrary / Deployer, Import.ImportPipeline, the Characters and Models tabs).
public sealed class SwitchOotMode : GameMode
{
    public override string Id => "switch-oot";
    public override string Title => "Ocarina of Time (Switch 2)";
    public override GameId Game => GameId.OcarinaOfTime;
    public override Platform Platform => Platform.Switch2;
    public override string Description => "The Switch 2 remake. Models are BFRES (.bfres.zs), textures BNTX, voices BARS/BWAV; mods are romfs folders loaded by Eden or Ryujinx, with a merged RESTBL.";

    public override IReadOnlyList<ModFormat> Formats { get; } =
    [
        new(".bfres.zs", "game model (zstd, game dictionary)", true, true),
        new(".bntx.zs", "game textures", true, true),
        new(".pack.zs / .sarc.zs", "archives (merged on install)", true, true),
        new(".fbx .gltf .glb .obj .dae .blend", "3D files (import)", true, false),
        new(".zobj .otr .o2r", "N64 / Ship of Harkinian models (import)", true, false),
        new(".glb", "game model export", false, true),
    ];

    public override IReadOnlyList<FeatureSupport> Features { get; } =
    [
        new(Feature.ModLibrary, Support.Full, "library with load order, clash solving and archive merging"),
        new(Feature.Install, Support.Full, "Eden / Ryujinx romfs folders, merged RESTBL"),
        new(Feature.ModelImport, Support.Full, "FBX/GLB/.blend/.zobj/.otr onto any character"),
        new(Feature.ModelExport, Support.Full, "BFRES + BNTX, GLB export"),
        new(Feature.Characters, Support.Full, "every character in the game dump"),
        new(Feature.Preview, Support.Full, "textured preview of the built model"),
        new(Feature.GameAnimations, Support.Full, "the game's own animations"),
        new(Feature.ModelSwap, Support.Full, "any character onto any other"),
        new(Feature.Textures, Support.Full, "base colour, detail maps, transparency"),
        new(Feature.Voice, Support.Full, "voice swaps (BARS/BWAV)"),
        new(Feature.Equipment, Support.Full, "items and weapons swaps"),
        new(Feature.ClothPhysics, Support.Full, "cloth bones in the preview"),
        new(Feature.FaceExpressions, Support.Full, "face bones and expression checks"),
        new(Feature.Lods, Support.Full, "LOD chains"),
        new(Feature.Restbl, Support.Full, "RESTBL rebuilt on install"),
    ];

    public override IReadOnlyList<ModeCharacter> Characters { get; } =
        [new("catalog", "Every character in the game dump", "listed by the Characters tab from the .nup")];

    public override IEnumerable<InstallTarget> DetectTargets()
    {
        // every Switch emulator found by name (Lichii, Eden, Ryujinx and the yuzu family)
        foreach (var e in DeployTarget.Detect())
            yield return new InstallTarget(e.Name, TargetKind.SwitchEmulator, e.Path, true,
                                           e.Layout == TargetLayout.Ryujinx ? "mods/contents/<title id>/<mod>/romfs" : "load/<title id>/<mod>/romfs");
        // PC recompilations (Ocarina Reborn): <exe folder>\mods\<mod>\romfs. Called off the UI thread (ModesPanel's Busy).
        foreach (var r in RecompTargets.ScanAsync().GetAwaiter().GetResult())
            yield return new InstallTarget(r.Name, TargetKind.SwitchEmulator, r.Path, true, "mods/<mod>/romfs (next to the recomp's exe)");
    }
}
