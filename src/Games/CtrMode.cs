namespace OotModStudio.Games;

/// Ocarina of Time 3D / Majora's Mask 3D (Nintendo 3DS, Grezzo): models are CMB inside ZAR (OoT3D) / GAR (MM3D)
/// archives, animations CSAB, textures in the CMB or CTXB. Mods are romfs replacements through LayeredFS: Citra /
/// Azahar / Lime3DS read load/mods/&lt;title id&gt;/romfs, Luma3DS reads luma/titles/&lt;title id&gt;/romfs on the SD card.
public sealed class CtrMode(GameId game) : GameMode
{
    public override string Id => game == GameId.OcarinaOfTime ? "3ds-oot" : "3ds-mm";
    public override string Title => game == GameId.OcarinaOfTime ? "Ocarina of Time 3D (3DS)" : "Majora's Mask 3D (3DS)";
    public override GameId Game => game;
    public override Platform Platform => Platform.Ctr;
    public override string Description => game == GameId.OcarinaOfTime
        ? "OoT3D: CMB models in .zar archives (romfs/actor), CTXB textures, CSAB animations; installed as LayeredFS romfs replacements."
        : "MM3D: CMB models in .gar archives (often LZ11-compressed .gar.lzs), CTXB textures, CSAB animations; installed as LayeredFS romfs replacements.";

    /// Title IDs (USA, Europe, Japan).
    public IReadOnlyList<(string Region, string TitleId)> TitleIds => game == GameId.OcarinaOfTime
        ? [("USA", "0004000000033500"), ("EUR", "0004000000033600"), ("JPN", "0004000000033400")]
        : [("USA", "0004000000125500"), ("EUR", "0004000000125600"), ("JPN", "0004000000125400")];

    public override IReadOnlyList<ModFormat> Formats { get; } =
    [
        new(game == GameId.OcarinaOfTime ? ".zar" : ".gar / .gar.lzs", "Grezzo archive (read, repack)", true, true),
        new(".cmb", "model (read: skeleton, meshes, materials, textures; write: texture replacement)", true, true),
        new(".ctxb", "texture bundle (read, re-encode)", true, true),
        new(".csab", "skeletal animation (listed, not decoded)", false, false),
        new(".lzs / LZ11", "compression (read, write)", true, true),
    ];

    public override IReadOnlyList<FeatureSupport> Features { get; } =
    [
        new(Feature.ModLibrary, Support.Full, "per-mode library (mod.json + romfs files)"),
        new(Feature.Install, Support.Full, "LayeredFS romfs folders: Citra/Azahar/Lime3DS load/mods, Luma3DS luma/titles on the SD card"),
        new(Feature.ModelImport, Support.Partial, "CMB models are read as import sources (use a 3DS character on Switch or N64); importing a new model INTO a CMB isn't written yet"),
        new(Feature.ModelExport, Support.Partial, "archives repacked with replaced files; CMB texture replacement; no new CMB geometry"),
        new(Feature.Characters, Support.Partial, "the .zar/.gar archives of your romfs dump (Link's by default)"),
        new(Feature.Preview, Support.Partial, "CMB read into the app's viewer in its bind pose"),
        new(Feature.GameAnimations, Support.No, "CSAB animations are listed but not decoded"),
        new(Feature.ModelSwap, Support.Partial, "whole-archive swaps between characters that share a skeleton (variants of one character); different skeletons need CMB rebinding, not done"),
        new(Feature.Textures, Support.Full, "replace CMB/CTXB textures, re-encoded to the slot's own format (ETC1, ETC1A4, RGBA8, RGB565, RGBA4444, RGBA5551, L8, A8, LA8)"),
        new(Feature.Voice, Support.No, "3DS sound archives (BCSAR) aren't handled"),
        new(Feature.Equipment, Support.Partial, "equipment models are separate .zar/.gar files: swappable as whole files"),
        new(Feature.ClothPhysics, Support.No, "no cloth simulation in the preview"),
        new(Feature.FaceExpressions, Support.No, "eyes and mouth are texture animations (.cmab), shown in their first frame"),
        new(Feature.Lods, Support.No, "single detail level"),
        new(Feature.Restbl, Support.No, "not needed on 3DS"),
    ];

    public override IReadOnlyList<ModeCharacter> Characters => game == GameId.OcarinaOfTime
        ? [new("actor/zelda_link_child_new.zar", "Young Link", "default name; the real list comes from your romfs dump"),
           new("actor/zelda_link_boy_new.zar", "Adult Link", "default name; the real list comes from your romfs dump")]
        : [new("actors/zelda2_link_child_new.gar.lzs", "Link (human)", "default name; the real list comes from your romfs dump")];

    /// Character archives in a romfs dump: every .zar/.gar(.lzs) under actor(s)/.
    public IEnumerable<ModeCharacter> CharactersIn(string romfs)
    {
        if (!Directory.Exists(romfs)) yield break;
        foreach (var f in Directory.EnumerateFiles(romfs, "*.*", SearchOption.AllDirectories))
        {
            var n = f.ToLowerInvariant();
            if (!(n.EndsWith(".zar") || n.EndsWith(".gar") || n.EndsWith(".gar.lzs") || n.EndsWith(".zar.lzs"))) continue;
            var rel = Path.GetRelativePath(romfs, f).Replace('\\', '/');
            yield return new ModeCharacter(rel, Path.GetFileName(f), "from the romfs dump");
        }
    }

    public override IEnumerable<InstallTarget> DetectTargets()
    {
        var roots = new List<(string Name, string Root)>();
        foreach (var n in new[] { "Citra", "Azahar", "Lime3DS", "Lime3DS-Mainline" })
        {
            var r = Path.Combine(GameModes.AppData, n);
            if (Directory.Exists(r)) roots.Add((n, r));
        }
        foreach (var dir in GameModes.FindExeFolders(["citra-qt.exe", "citra.exe", "azahar.exe", "lime3ds.exe", "lime3ds-gui.exe"]))
        {
            // portable installs keep their data in user/ (or next to the exe)
            var user = Path.Combine(dir, "user");
            var parent = Path.GetDirectoryName(dir);
            string root = Directory.Exists(user) ? user
                        : Directory.Exists(Path.Combine(dir, "load")) || parent == null ? dir
                        : Directory.Exists(Path.Combine(parent, "load")) && Directory.Exists(Path.Combine(parent, "nand")) ? parent : dir;
            roots.Add(((root == parent ? Path.GetFileName(parent) : Path.GetFileName(dir)) + " (portable)", root));
        }
        foreach (var (name, root) in roots.DistinctBy(r => r.Root, StringComparer.OrdinalIgnoreCase))
            foreach (var (region, tid) in TitleIds)
            {
                var f = Path.Combine(root, "load", "mods", tid);
                yield return new InstallTarget($"{name} {region}", TargetKind.CtrEmulator, f, Directory.Exists(f), "load/mods/<title id>/romfs/<path>");
            }
        foreach (var d in DriveInfo.GetDrives().Where(d => d.DriveType == DriveType.Removable && d.IsReady))
            if (Directory.Exists(Path.Combine(d.RootDirectory.FullName, "luma")))
                foreach (var (region, tid) in TitleIds)
                    yield return new InstallTarget($"Luma3DS SD {d.Name} {region}", TargetKind.Luma3ds, Path.Combine(d.RootDirectory.FullName, "luma", "titles", tid), true,
                                                   "luma/titles/<title id>/romfs/<path> (enable game patching in the Luma3DS menu)");
    }

    /// Files of a 3DS mod are stored by their romfs path ("romfs/actor/x.zar"): they land at the same path in the target.
    public override string? InstallPath(InstallTarget target, string modName, string fileName)
    {
        if (target.Kind is not (TargetKind.CtrEmulator or TargetKind.Luma3ds)) return null;
        var rel = fileName.Replace('\\', '/');
        if (!rel.StartsWith("romfs/", StringComparison.OrdinalIgnoreCase) && !rel.StartsWith("exefs/", StringComparison.OrdinalIgnoreCase)) rel = "romfs/" + rel;
        return Path.Combine(target.Folder, rel.Replace('/', Path.DirectorySeparatorChar));
    }

    /// Mods placed in the title folder's root (not under romfs/) aren't loaded by LayeredFS: a common mistake.
    public static IEnumerable<string> MisplacedFiles(string titleFolder)
    {
        if (!Directory.Exists(titleFolder)) yield break;
        foreach (var f in Directory.EnumerateFiles(titleFolder))
        {
            var n = Path.GetFileName(f).ToLowerInvariant();
            if (n is "code.bps" or "code.ips" or "exheader.bin" or "banner.bin" or "icon.bin") continue;
            yield return f;
        }
    }
}
