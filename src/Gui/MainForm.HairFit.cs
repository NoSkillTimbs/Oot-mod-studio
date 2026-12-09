using OotModStudio.Gui.Shell2;
using OotModStudio.Import.Swap;
using OotModStudio.Mods;

namespace OotModStudio.Gui;

/// Long hair over the equipment (1.5.4; Import/Swap/HairOverEquipment), in the window:
///  * Settings › Mods › "Lay long hair over the equipment" (StudioConfig.HairOverEquipment, on by default): the one
///    switch every path reads (a swap onto Link, the Position panel's save, an import onto the player, a mod
///    package's import, and the action below);
///  * the mod menu's "Fit long hair over equipment" (and the palette's command for the working mod): the fit of a
///    mod already in the library, inside a write session, with the mod's backups; what it did goes in the status line.
public sealed partial class MainForm
{
    internal const string HairSetting = "Lay long hair over the equipment";
    internal const string HairHint = "A playable character's long hair rests on the shield, sheath and sword on the back instead of passing through them, and follows them when you move them in the Position panel. Used by swaps onto Link, imports and the mod menu's “Fit long hair over equipment”. Off: hair is left as the character's own.";
    internal const string FitLongHairText = "Fit long hair over equipment";

    readonly ToggleSwitch _hairToggle = new() { AccessibleName = HairSetting };

    /// Settings › Mods' switch (and the palette's): saved at once.
    internal void UseHairOverEquipment(bool on)
    {
        if (_hairToggle.Checked != on) _hairToggle.SetQuiet(on);
        if (_cfg.HairOverEquipment == on) return;
        _cfg.HairOverEquipment = on;
        _cfg.Save();
        // (conflict 5 of the 2026-11-26 review: "Mods already fitted keep their hair as it is" wasn't so: a swap made
        // again with the switch off writes the character's own, unfitted hair)
        Log(on ? "Long hair is laid over the equipment from now on (swaps onto Link, imports, the Position panel)." : "Long hair is left as the character's own from now on. Mods already fitted keep their hair until they're swapped again: a new swap writes the character's own hair.");
    }

    /// The switch's row, for the Mods card.
    Control HairSwitchRow()
    {
        _hairToggle.SetQuiet(_cfg.HairOverEquipment);
        _hairToggle.CheckedChanged += (_, _) => UseHairOverEquipment(_hairToggle.Checked);
        return SwitchRow(HairSetting, HairHint, _hairToggle);
    }

    /// The mod menu's "Fit long hair over equipment": the long hair of the mod's playable characters laid over the
    /// stowed shield, sheath and sword (HairOverEquipment.ApplyToMod), for a mod the app didn't make as a swap or
    /// after its equipment was moved. One write session; each file written has its backup in the mod.
    internal async Task FitLongHair(LibraryMod m)
    {
        if (!_cfg.HairOverEquipment) { Say($"“{HairSetting}” is off in Settings › Mods, so “{m.Name}” is left as it is."); return; }
        var target = ModWrites.For(_studio, m.Folder);
        ModWriteSession writing;
        try { writing = await OpenModWriteAsync(target, $"the hair fit of {m.Name}"); }
        catch (ModWriteRefusedException e) { Say(e.Message); return; }
        using (writing)
        {
            SwapResult res;
            // the fit policy for this operation: the settings (FitPolicy.From), the same value the command line builds
            var policy = FitPolicy.From(_cfg);
            try { res = await Task.Run(() => HairOverEquipment.ApplyToMod(_studio, target, policy: policy)); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException or InvalidOperationException)
            {
                writing.Fail();
                Say($"“{m.Name}”: the long hair couldn't be fitted: {e.Message}");
                return;
            }
            if (res.Written.Count == 0 && res.Warnings.Count > 0) writing.Fail(); else writing.Commit();
            Say(HairOverEquipment.Summary(res, m.Name));
            foreach (var w in res.Written) Log($"  wrote {w.RomfsPath}{(w.Backup != null ? " (previous copy backed up)" : "")}");
            foreach (var n in res.Notes) Log("  " + n);
            foreach (var w in res.Warnings) Log("  warning: " + w);
            if (res.Written.Count == 0) return;
            RefreshMods(); RefreshInstallState();
            if (m.Enabled) Log("  the mod is on: install it (Ctrl+I) to see the hair in game.");
        }
    }
}
