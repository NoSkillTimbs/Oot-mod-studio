namespace OotModStudio.Import.Swap;

/// How a playable character's files are finished (<see cref="PlayerFinish"/>), as ONE value built once per operation
/// (architecture review 2026-11-26, candidate D4): the app's settings, then the command line's flags over them. Every
/// path that finishes a player model takes it (a swap's write through <see cref="SwapOptions.Fit"/>, the Position
/// panel's save, a mod package's import, a 3D import onto the player, the library mod's fix), so the GUI, the command
/// line and the export agree on the switch (bug B11), and a cache of fitted files keys on <see cref="CacheKey"/>
/// instead of re-encoding the switches by hand.
///
/// Seam: this is the one place config + flags become fit choices; the fits never read StudioConfig themselves.
public sealed record FitPolicy
{
    /// Long hair rests on the stowed shield, sheath and sword (<see cref="HairOverEquipment"/>): Settings › Mods
    /// (StudioConfig.HairOverEquipment, on by default); the command line's --no-hair-over-equip / --hair-over-equip.
    public bool HairOverEquipment { get; init; } = true;

    /// Arm covers (gauntlets, sleeves, suits) take the arm skin's weights (<see cref="PlayerFit.ArmCoverFit"/>).
    /// OFF by default: the user hasn't confirmed it in game yet (2026-11-26). The setting StudioConfig.ArmCovers
    /// (no switch in the window yet) turns it on; the command line's --arm-covers / --no-arm-covers win for one run.
    public bool ArmCovers { get; init; }

    /// The clip check (<see cref="Fit.ClipCheck"/>): the body against everything the game draws over it, on every path
    /// that finishes a player (a swap and the mod check: listed only). ON by default; the command line's
    /// --no-clip-check turns it off for one run.
    public bool ClipCheck { get; init; } = true;

    /// The clip check's automatic fixes on an import (<see cref="Fit.ClipFix"/>): hide the faces wholly under the worn
    /// gauntlets / boots through the game's hide groups (decision 7), and pull partly covered skin in by up to 6 mm
    /// (decision 8). Hiding is ON by default (approved 2026-11-26): it hides only skin that can't be seen while the gear
    /// is worn. Pulling in is OFF by default (integration pass 3): it moved 6 vertices that show when the gear is NOT
    /// worn, and an import keeps its own shape; it is an opt-in: --clip-pull for every clip of one run, or "Pull in" on one
    /// row of the import screen's clip list (kept as "pull|&lt;clip&gt;" in the mod's .import-adjust.json). --no-clip-fix
    /// turns hiding and pulling off for one run (the check still lists).
    public bool ClipHide { get; init; } = true;
    public bool ClipPull { get; init; }

    /// The gear fit (<see cref="Fit.ClipShrink"/>): skin through a worn gauntlet or boot (fins included, up to 70 mm) is
    /// drawn as a slimmer copy in that piece's own model while it is worn, its own faces hidden then; the body is
    /// unchanged without the gear. OFF by default (2026-12-02, integration pass): the user's in-game test failed (feet
    /// stayed hidden after the boots came off, fingers vanished under the gauntlets, the slimmer copy wasn't drawn).
    /// --clip-shrink turns it on for one run (and with it the clip fix on a player swap of a game character, which is
    /// otherwise check-only as before the gear fit); --no-clip-shrink is still accepted; --no-clip-fix turns it off too.
    public bool ClipShrink { get; init; }

    /// Helper bones that follow another part of the body on the swapped-in character than on Link follow his
    /// (<see cref="SwapParents"/>: a sleeve hung from the collarbone then follows the arm). On by default
    /// (Dampé's sleeve stretching while climbing, gone in game with it); --no-follow-parents turns it off for one run.
    public bool FollowParents { get; init; } = true;

    /// Hair on, arm covers off: what a swap made without settings (a test, an old caller) gets.
    public static FitPolicy Default { get; } = new();

    /// The policy for one operation: the settings (null: the defaults), then the flags in <paramref name="args"/>
    /// (each one found is removed from the list, the way the command line reads its flags):
    /// --no-hair-over-equip / --hair-over-equip, --arm-covers / --no-arm-covers. A flag wins over the setting.
    public static FitPolicy From(Workspace.StudioConfig? config, IList<string>? args = null)
    {
        var p = new FitPolicy { HairOverEquipment = config?.HairOverEquipment ?? true, ArmCovers = config?.ArmCovers ?? false };
        if (args == null) return p;
        bool noHair = args.Remove("--no-hair-over-equip"), hair = args.Remove("--hair-over-equip");
        bool arm = args.Remove("--arm-covers"), noArm = args.Remove("--no-arm-covers");
        if (noHair) p = p with { HairOverEquipment = false }; else if (hair) p = p with { HairOverEquipment = true };
        if (arm && !noArm) p = p with { ArmCovers = true }; else if (noArm) p = p with { ArmCovers = false };
        if (args.Remove("--no-clip-check")) p = p with { ClipCheck = false };
        if (args.Remove("--clip-pull")) p = p with { ClipPull = true };
        bool shrink = args.Remove("--clip-shrink"), noShrink = args.Remove("--no-clip-shrink");
        if (shrink && !noShrink) p = p with { ClipShrink = true }; else if (noShrink) p = p with { ClipShrink = false };
        bool follow = args.Remove("--follow-parents"), noFollow = args.Remove("--no-follow-parents");
        if (noFollow) p = p with { FollowParents = false }; else if (follow) p = p with { FollowParents = true };
        if (args.Remove("--no-clip-fix")) p = p with { ClipHide = false, ClipPull = false, ClipShrink = false };
        return p;
    }

    /// PlayerFit's settings under this policy (<paramref name="baseSettings"/>: the rest of them, default PlayerFit's).
    public PlayerFit.Settings Player(PlayerFit.Settings? baseSettings = null) => (baseSettings ?? PlayerFit.Default) with { ArmCovers = ArmCovers };

    /// This policy's part of a cache key: two operations with the same files and the same key fit the same.
    public string CacheKey => $"hair {(HairOverEquipment ? "on" : "off")}; arm covers {(ArmCovers ? "on" : "off")}; clips {(ClipCheck ? "check" : "off")}{(ClipCheck && ClipHide ? "+hide" : "")}{(ClipCheck && ClipPull ? "+pull" : "")}{(ClipCheck && ClipHide && ClipShrink ? "+fit" : "")}{(FollowParents ? "; parents" : "")}";
}
