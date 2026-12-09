using OotModStudio.Catalog;
using OotModStudio.Mods;
using OotModStudio.Containers;

namespace OotModStudio.Dialogue;

/// A swap found in a mod: <paramref name="Target"/> shows the model of <paramref name="Source"/> (its actor pack's
/// model is in the source's model project, as a swap writes it: "Npc_Zora_ZU_Ruto_Child.Swap_Npc_Kokiri_Saria_Child").
public sealed record SwapName(string Target, string Source, string ModelPath);

/// The name on a swapped character's text box. A character's name plate is its line "&lt;actor&gt;_Name" in
/// ActorMsg/Npc.msbt, one per language (Saria; German "Salia"). With Saria showing Ruto's model, her line takes Ruto's
/// name in each language, so her text boxes say Ruto. A character with no name line of its own (adult Saria) has no
/// name plate to change and is left out; so is a swap between two models of one character (both named Ruto).
/// Not checked in the game yet: that the name plate is read from this line (the app's text box preview takes it so).
public static class SwapNames
{
    public const string File = "ActorMsg/Npc.msbt";
    public const string Suffix = "_Name";

    static string Project(string modelPath) => Path.GetFileName(modelPath.Replace('\\', '/')).Split('.')[0];

    /// Every character with a name plate whose model in the mod is another named character's.
    public static List<SwapName> Find(Studio studio, string? modRoot)
    {
        var res = new List<SwapName>();
        if (string.IsNullOrEmpty(modRoot) || studio.Vanilla == null || !studio.EnsureExternalStrings()) return res;
        var named = Named(studio);
        // which character a model project belongs to in the game (the first named one that uses it)
        var owner = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var a in named)
            if (ActorIndex.Read(studio, a, null)?.ModelPath is { } p) owner.TryAdd(Project(p), a);
        foreach (var t in named)
        {
            string? game = ActorIndex.Read(studio, t, null)?.ModelPath, now = ActorIndex.Read(studio, t, modRoot)?.ModelPath;
            if (now == null || string.Equals(now, game, StringComparison.OrdinalIgnoreCase)) continue;
            if (!owner.TryGetValue(Project(now), out var s) || s == t) continue;
            if (game != null && owner.TryGetValue(Project(game), out var own) && own == s) continue;   // still its own character
            res.Add(new SwapName(t, s, now));
        }
        return res;
    }

    /// The actors with a name line, from the game's default-language messages.
    static List<string> Named(Studio studio) =>
        DialogueStore.Load(studio).Lines(File).Select(l => l.Label).Where(l => l.EndsWith(Suffix, StringComparison.Ordinal))
            .Select(l => l[..^Suffix.Length]).ToList();

    /// What <see cref="Apply"/> would change, in the default language: (target, its name in the mod now, the name it
    /// gets). Empty when every swapped character already carries its source's name.
    public static List<(string Target, string From, string To)> Changes(Studio studio, string? modRoot)
    {
        var res = new List<(string, string, string)>();
        var swaps = Find(studio, modRoot);
        if (swaps.Count == 0) return res;
        var game = DialogueStore.Load(studio);
        var mod = DialogueStore.Load(studio, DialogueStore.DefaultLanguage, modRoot);
        foreach (var s in swaps)
        {
            string? to = game.Find(File, s.Source + Suffix)?.Markup, from = mod.Find(File, s.Target + Suffix)?.Markup;
            if (to != null && from != null && from != to) res.Add((s.Target, from, to));
        }
        return res;
    }

    /// Gives each swapped character its source's name in every language archive of the mod (each the game's name of
    /// the source in that language). Returns the archives written (backed up first); empty when nothing needs it.
    public static List<ModWrite> Apply(Studio studio, ModTarget mod)
    {
        var written = new List<ModWrite>();
        var swaps = Find(studio, mod.Root);
        if (swaps.Count == 0) return written;
        foreach (var (lang, path) in DialogueStore.Archives(studio))
        {
            // one writer of the mod's copy at a time (DLG-B3); the game's copy is read once per dump, and the mod's
            // once per swap (DLG-P1: the copy Changes unpacked, kept by DialogueStore.KeepModArchives while the swap writes)
            using var held = GameText.Hold(mod.Root, path);
            var (gamePlain, gameMembers) = DialogueStore.GameArchive(studio, path);
            var theirs = DialogueStore.ModArchive(studio.Game, mod.Root, path) ?? gamePlain;
            var gameNames = gameMembers.TryGetValue(File, out var gd) ? MsbtFile.Parse(gd) : null;
            var sarc = GameSarc.Open(theirs);
            int i = sarc.Entries.FindIndex(e => e.Name == File);
            if (i < 0 || gameNames == null) continue;
            var m = MsbtFile.Parse(sarc.Entries[i].Data);
            bool changed = false;
            foreach (var s in swaps)
            {
                if (gameNames.Get(s.Source + Suffix) is not { } to || m.Get(s.Target + Suffix) is not { } now) continue;
                if (now.AsSpan().SequenceEqual(to)) continue;
                m.Set(s.Target + Suffix, to);
                changed = true;
            }
            if (!changed) continue;
            sarc.Entries[i] = sarc.Entries[i] with { Data = m.Write() };
            var plain = sarc.Write();
            var w = ModWrites.Write(studio, mod, path, plain);
            DialogueStore.NoteWritten(w.File, plain);   // the text pass that follows reads these bytes, not the file again
            written.Add(w);
        }
        return written;
    }
}
