using OotModStudio.Gui.Shell2;
using OotModStudio.Import.Swap;
using OotModStudio.Mods;

namespace OotModStudio.Gui;

// OWNER: E
/// Characters › Equipment › Position: which swap the section edits and saves, and whether Save can run.
///
/// One swap puts one source character's body on one player, and the offsets are kept per swap in the mod that holds
/// it (<see cref="EquipmentOffsets"/>, keyed by the swap's model). Before 1.5.4 test 4 the section only edited the
/// working mod's swap from the SOURCE character's entry (Dampé): on the player's own entry (Link › Adult showing the
/// mod's Dampé body, the body the user looks at) Save stayed off with "pick Dampe_001 in the list to move Dampe_001's
/// equipment". Now both entries edit the same swap: the player's entry the swap of the mod whose body it shows (the
/// winner of the player's pack, the working mod first, as the list draws it), the source's entry the working mod's
/// swap of that character, else the one the shown player's pack has.
internal static class EquipSwapChoice
{
    /// The swap the section edits: <paramref name="Mod"/> holds it, it puts <see cref="SwappedPlayer.Name"/> on
    /// <paramref name="Player"/>. <paramref name="OnTarget"/>: picked from the player's own entry (Link › Adult showing
    /// the mod's body), else from the swap's source character. <paramref name="Also"/>: another mod in view swaps a
    /// body onto the same player too (said, so it is clear which one is shown and saved).
    internal sealed record Holder(ModTarget Mod, SwappedPlayer Swap, string Player, bool OnTarget, string? Also = null)
    {
        /// The section's state is kept per mod and player: the same from both sides, so a point moved on one entry
        /// shows on the other.
        public string Key => KeyOf(Mod, Player);
    }

    /// The section's key for a mod and player (the root as a full path, so the working mod and the load order's copy
    /// of it are the same mod).
    internal static string KeyOf(ModTarget mod, string player) => $"{Norm(mod.Root)}|{player}";

    /// What is selected: the player the equipment is for, whether the selected entry is that player himself (no
    /// "Play on" pick), the selected entry's model project, and whether the list shows the enabled mods' models.
    internal sealed record Shown(string Player, bool OnTarget, string? SelectedArchive, bool ShowMods);

    internal static string PlayerWords(string player) => player == "Player_Adult" ? "Adult Link" : "Young Link";

    static bool Same(ModTarget a, ModTarget b) => string.Equals(Norm(a.Root), Norm(b.Root), StringComparison.OrdinalIgnoreCase);

    static string Norm(string root)
    {
        try { return Path.GetFullPath(root).TrimEnd('\\', '/'); }
        catch (Exception e) when (e is ArgumentException or NotSupportedException or PathTooLongException) { return root; }
    }

    /// The swap the section edits for <paramref name="s"/>, or null.
    /// <param name="working">the working mod (null: none)</param>
    /// <param name="packWinner">the mod whose copy of the player's pack the game loads (the working mod first,
    /// switched on or not; else the first enabled mod that has it): the body the player's entry shows</param>
    /// <param name="swapOf">a mod's swap onto a player (null: none)</param>
    /// <param name="inView">the mods in view (enabled, and the working mod), for <see cref="Holder.Also"/></param>
    internal static Holder? Find(Shown s, ModTarget? working, ModTarget? packWinner, Func<ModTarget, string, SwappedPlayer?> swapOf, IEnumerable<ModTarget>? inView = null)
    {
        Holder? found = null;
        // the working mod as itself when the load order's winner is it (the same folder)
        if (working != null && packWinner != null && Same(working, packWinner)) packWinner = working;
        if (s.OnTarget)
        {
            // the body the player's entry shows: only with the mods' models shown (else it is Link's own body)
            if (s.ShowMods && packWinner != null && swapOf(packWinner, s.Player) is { } swap) found = new Holder(packWinner, swap, s.Player, true);
        }
        else if (!string.IsNullOrEmpty(s.SelectedArchive))
        {
            foreach (var m in new[] { working, packWinner })
                if (m != null && swapOf(m, s.Player) is { } swap && swap.ModelProject == s.SelectedArchive) { found = new Holder(m, swap, s.Player, false); break; }
        }
        if (found == null || inView == null) return found;
        var others = inView.Where(m => !Same(m, found.Mod)).DistinctBy(m => Norm(m.Root), StringComparer.OrdinalIgnoreCase)
                           .Where(m => swapOf(m, s.Player) != null).Select(m => $"“{m.Name}”").ToList();
        if (others.Count == 0) return found;
        string who = others.Count == 1 ? others[0] : string.Join(", ", others.Take(others.Count - 1)) + " and " + others[^1];
        return found with
        {
            Also = $"{who} swap{(others.Count == 1 ? "s" : "")} a body onto {PlayerWords(s.Player)} too; “{found.Mod.Name}” loads first, so its swap is the one shown and saved here.",
        };
    }

    /// The line over the sliders: which swap in which mod Save writes.
    internal static string Caption(Holder h) =>
        $"Editing {h.Swap.Name} on {PlayerWords(h.Player)} in “{h.Mod.Name}”" + (h.Also != null ? ". " + h.Also : "");

    /// Whether Save (<paramref name="forFit"/>: Auto-fit, which needs no edit) can run, and why not, in words for the
    /// selected entry: never "go and pick another entry" when the body shown here is the swap's.
    internal static GateState SaveGate(bool saving, string? bone, bool hasDump, ModTarget? working, Holder? holder, Shown s,
                                       Func<ModTarget, string, SwappedPlayer?> swapOf, bool moved, Action pickMod, Action setUp, Action showMods, bool forFit = false)
    {
        string verb = forFit ? "fit" : "move";
        if (saving) return GateState.Closed("Saving…");
        if (bone == null) return GateState.Closed("Attach a sword, shield or mask above first.");
        if (!hasDump) return GateState.Closed("Set your game dump first: the swap is made again from it.", "Set it up", setUp);
        if (holder == null)
        {
            string pw = PlayerWords(s.Player);
            if (s.OnTarget && !s.ShowMods)
                return GateState.Closed($"Turn on “Show modded models” to see the body your mod puts on {pw} and {verb} its equipment here.", "Show them", showMods);
            if (working is not { } mod)
                return s.OnTarget
                    ? GateState.Closed($"No mod in view swaps a body onto {pw}: swap a character onto him first (Swap model), then {verb} the equipment here.")
                    : GateState.Closed("No working mod yet.", "Pick one", pickMod);
            if (!s.OnTarget && swapOf(mod, s.Player) is { } other)
                return GateState.Closed($"“{mod.Name}” puts {other.Name} on {pw}, not this character, so there is no swapped body here to {verb} the equipment on.");
            return GateState.Closed($"“{mod.Name}” has no swap onto {pw}: swap a character onto him first (Swap model), then {verb} the equipment here.");
        }
        if (!forFit && !moved) return GateState.Closed($"Nothing to save: this is where “{holder.Mod.Name}” has it.");
        return GateState.Ready;
    }
}
