namespace OotModStudio.Games;

/// One program a game can be played on: an emulator, a PC port or a recompilation. Each mode has its own list; the
/// one picked in that game's Settings decides which install targets are used, and its folder (when set) adds a target.
public sealed record GameRuntime(string Id, string Name, TargetKind[] Kinds, string[] Exes, string Help);

/// What the per-game "game files" setting points at.
public sealed record GameFileKind(string Label, string Help, bool Folder, string Filter);

public static class GameRuntimes
{
    public static IReadOnlyList<GameRuntime> For(GameMode m) => m.Platform switch
    {
        Platform.N64 when m.Game == GameId.OcarinaOfTime =>
        [
            new("soh", "Ship of Harkinian", [TargetKind.ShipMods], ["soh.exe"], "PC port: .o2r/.otr packs in its mods folder."),
            new("ml64", "ModLoader64 (Z64Online, emulator)", [TargetKind.ModLoader64], ["modloader64-gui.exe", "ModLoader64-GUI.exe"], "The .zobj is loaded from Z64Online's custom model menu."),
        ],
        Platform.N64 =>
        [
            new("recomp", "Zelda64Recomp (PlayerModelManager)", [TargetKind.RecompPlayerModels, TargetKind.RecompMods], ["Zelda64Recompiled.exe"], "Recompilation: .zobj models through the PlayerModelManager mod."),
            new("2ship", "2 Ship 2 Harkinian", [TargetKind.ShipMods], ["2ship.exe"], "PC port: .o2r/.otr packs in its mods folder."),
            new("ml64", "ModLoader64 (Z64Online, emulator)", [TargetKind.ModLoader64], ["modloader64-gui.exe", "ModLoader64-GUI.exe"], "The .zobj is loaded from Z64Online's custom model menu."),
        ],
        Platform.Ctr =>
        [
            new("citra", "Citra / Azahar / Lime3DS (emulator)", [TargetKind.CtrEmulator], ["azahar.exe", "citra-qt.exe", "citra.exe", "lime3ds.exe", "lime3ds-gui.exe"], "LayeredFS: load/mods/<title id>/romfs."),
            new("luma", "Luma3DS (3DS console SD card)", [TargetKind.Luma3ds], [], "LayeredFS on the SD card: luma/titles/<title id>/romfs."),
        ],
        _ =>
        [
            new("switch", "Eden / Lichii / Ryujinx (emulator)", [TargetKind.SwitchEmulator], [], "Set in the Switch game's Settings."),
        ],
    };

    public static GameRuntime? Find(GameMode m, string? id) => For(m).FirstOrDefault(r => r.Id.Equals(id, StringComparison.OrdinalIgnoreCase));

    public static GameFileKind FileKind(GameMode m) => m.Platform switch
    {
        Platform.N64 => new(m.Game == GameId.OcarinaOfTime ? "Game files (ROM or oot.o2r)" : "Game files (ROM or mm.o2r)",
                            "Your own copy of the N64 game: the ROM (.z64/.n64/.v64) or the port's extracted game archive. Read only.",
                            false, "N64 game files (*.z64;*.n64;*.v64;*.o2r;*.otr)|*.z64;*.n64;*.v64;*.o2r;*.otr|All files|*.*"),
        Platform.Ctr => new("Game romfs folder", "An extracted romfs of your 3DS game (it holds actor/ or actors/). Its characters are listed in Characters. Read only.", true, ""),
        _ => new("Game dump (.nup)", "Set in the Switch game's Settings.", false, "NUP dumps (*.nup)|*.nup"),
    };

    /// The install targets a runtime's folder gives (the folder holding its exe, or for Luma3DS the SD card root).
    public static IEnumerable<InstallTarget> TargetsAt(GameMode m, GameRuntime r, string folder)
    {
        if (string.IsNullOrWhiteSpace(folder)) yield break;
        folder = folder.Trim();
        string label = $"{r.Name} (from Settings)";
        switch (r.Id)
        {
            case "soh" or "2ship":
                {
                    var mods = Path.GetFileName(folder).Equals("mods", StringComparison.OrdinalIgnoreCase) ? folder : Path.Combine(folder, "mods");
                    yield return new InstallTarget(label, TargetKind.ShipMods, mods, Directory.Exists(folder), "mods/<mod>/<pack>.o2r");
                    break;
                }
            case "recomp":
                {
                    bool portable = File.Exists(Path.Combine(folder, "portable.txt"));
                    var models = folder.Contains("playermodelmanager", StringComparison.OrdinalIgnoreCase) ? folder
                               : portable ? Path.Combine(folder, "mod_data", "yazmt_z64_playermodelmanager", "models") : N64Mode.RecompModelsFolder;
                    yield return new InstallTarget(label, TargetKind.RecompPlayerModels, models, Directory.Exists(folder),
                                                   portable ? "portable install: models beside the exe" : "mod_data/yazmt_z64_playermodelmanager/models/<mod>/<model>.zobj");
                    break;
                }
            case "ml64":
                yield return new InstallTarget(label, TargetKind.ModLoader64, folder, Directory.Exists(folder), "load the .zobj from Z64Online's custom model menu");
                break;
            case "citra" when m is CtrMode cm:
                {
                    // a portable install keeps its data in user/; an installed one in %APPDATA%\<name>
                    var user = Path.Combine(folder, "user");
                    string root = Directory.Exists(Path.Combine(folder, "load")) ? folder : Directory.Exists(user) ? user : folder;
                    foreach (var (region, tid) in cm.TitleIds)
                    {
                        var f = Path.Combine(root, "load", "mods", tid);
                        yield return new InstallTarget($"{label} {region}", TargetKind.CtrEmulator, f, Directory.Exists(f) || Directory.Exists(root), "load/mods/<title id>/romfs/<path>");
                    }
                    break;
                }
            case "luma" when m is CtrMode cm:
                foreach (var (region, tid) in cm.TitleIds)
                    yield return new InstallTarget($"{label} {region}", TargetKind.Luma3ds, Path.Combine(folder, "luma", "titles", tid), Directory.Exists(Path.Combine(folder, "luma")),
                                                   "luma/titles/<title id>/romfs/<path>");
                break;
        }
    }
}
