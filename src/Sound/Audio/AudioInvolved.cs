using System.Text.RegularExpressions;
using OotModStudio.Catalog;
using OotModStudio.Import.Swap;
using OotModStudio.Mods;

namespace OotModStudio.Sound.Audio;

/// One swap a mod holds, by actor: <paramref name="Onto"/> shows <paramref name="From"/>'s model ("Player_Child" shows
/// "Npc_Hylia_Dampe": Dampé replaces Young Link).
public sealed record ActorSwap(string Onto, string From);

/// Which sounds Characters › Audio shows with "Only the characters in this swap" on: the sounds of the selected
/// character and of the characters the working mod swaps it with, in either direction (Dampé replaces Young Link:
/// Young Link's and Dampé's). With no swap involved, the selected character's only.
///
/// A character's sounds are the cues of its banks, matched by name (the game names a character's banks after it,
/// verified on the dump): Young Link's are Player_Child (his voice and body sounds), Player (Link's shared sounds) and
/// PouchPlayer_Child; Adult Link's the same with Adult. An NPC's are its voice bank (NV_&lt;Type&gt;, or the per-language
/// NV_USen_Custom_&lt;Type&gt;) and its own sound banks (Npc_&lt;Type&gt;, Npc_&lt;Race&gt;_&lt;Type&gt;_002), where &lt;Type&gt; is the end of its
/// model id or actor name: Npc_Hylia_MU_Dampe -> NV_Dampe, Npc_Dampe, Npc_Hylia_Dampe_002 (NV_Dampe_Ghost is another
/// character: the ghost in the race). The voice bank the voice swap finds (VoiceSwap.VoiceBankFor) is added when given.
public static class AudioInvolved
{
    /// The characters involved for <paramref name="selected"/> (its actors), in order: the selected one first, then
    /// each swap partner (a character the mod puts in its place, or whose place it takes). Actor names.
    public static List<string> Partners(IReadOnlyCollection<string> selectedActors, IEnumerable<ActorSwap> swaps)
    {
        var res = new List<string>();
        foreach (var s in swaps)
        {
            if (selectedActors.Contains(s.Onto) && !selectedActors.Contains(s.From) && !res.Contains(s.From)) res.Add(s.From);
            else if (selectedActors.Contains(s.From) && !selectedActors.Contains(s.Onto) && !res.Contains(s.Onto)) res.Add(s.Onto);
        }
        return res;
    }

    /// The bank names (stems: "Player_Child", "NV_Dampe") among <paramref name="banks"/> that belong to the character
    /// with model id <paramref name="modelId"/> and actor names <paramref name="actors"/>.
    public static HashSet<string> BanksOf(string modelId, IEnumerable<string> actors, IEnumerable<string> banks)
    {
        var all = banks.ToHashSet(StringComparer.Ordinal);
        var res = new HashSet<string>(StringComparer.Ordinal);
        var names = actors.Append(modelId).Distinct().ToList();
        foreach (var player in new[] { "Player_Child", "Player_Adult" })
        {
            if (!names.Contains(player)) continue;
            string age = player[7..];
            foreach (var b in new[] { player, "Player", "PouchPlayer_" + age }) if (all.Contains(b)) res.Add(b);
        }
        if (res.Count > 0) return res;
        // the types the banks are named after: the model id's and actors' ends (Npc_Hylia_MU_Dampe, Npc_Hylia_Dampe -> Dampe)
        var types = new HashSet<string>(StringComparer.Ordinal);
        foreach (var n in names)
        {
            var m = Regex.Match(n, "^Npc_[A-Za-z]+_[A-Z]{2}_(.+)$");
            if (m.Success) types.Add(m.Groups[1].Value);
            var a = Regex.Match(n, "^(?:Npc|Enemy|Animal)_[A-Za-z]+_(.+)$");
            if (a.Success && !Regex.IsMatch(a.Groups[1].Value, "^[A-Z]{2}_")) types.Add(a.Groups[1].Value);
            var plain = Regex.Match(n, "^(?:Npc|Enemy|Animal)_(.+)$");
            if (plain.Success) types.Add(plain.Groups[1].Value);
        }
        types.RemoveWhere(t => t.Length < 3 || t is "Child" or "Adult" or "Boy" or "Girl" or "Man" or "Woman" or "Base");
        foreach (var b in all)
        {
            string rest = StemOf(b);
            if (rest.Length == 0) continue;
            if (names.Contains(b) || names.Any(n => Numbered(b, n))) { res.Add(b); continue; }
            if (types.Any(t => rest == t || Numbered(rest, t))) res.Add(b);
        }
        return res;
    }

    /// "NV_USen_Custom_Saria" -> "Saria", "NV_Dampe" -> "Dampe", "Npc_Hylia_Dampe_002" -> "Hylia_Dampe_002",
    /// "Npc_Dampe" -> "Dampe"; any other bank: "".
    static string StemOf(string bank)
    {
        var m = Regex.Match(bank, "^NV_(?:[A-Z]{2}[a-z]{2}_)?(?:Custom_)?(.+)$");
        if (m.Success) return m.Groups[1].Value;
        if (bank.StartsWith("Npc_", StringComparison.Ordinal)) return bank[4..];
        return "";
    }

    /// <paramref name="s"/> is <paramref name="stem"/> with a number after it ("Npc_Hylia_Dampe_002").
    static bool Numbered(string s, string stem) => s.Length > stem.Length + 1 && s.StartsWith(stem + "_", StringComparison.Ordinal) && s[(stem.Length + 1)..].All(char.IsDigit);

    /// The cues of <paramref name="cat"/> held by any of <paramref name="banks"/> (stems).
    public static HashSet<string> CuesIn(AudioCatalog cat, IReadOnlySet<string> banks) =>
        cat.Entries.Where(e => e.Banks.Any(b => banks.Contains(AudioCatalog.BankName(b)))).Select(e => e.Cue).ToHashSet(StringComparer.Ordinal);

    /// The swaps <paramref name="modRoot"/> holds, by actor: a player swap (Young or Adult Link shows another
    /// character's model) and each character swap (a character's pack shows Swap_&lt;actor&gt;). Reads the mod's packs;
    /// call it off the window's thread.
    public static List<ActorSwap> SwapsIn(Studio studio, string? modRoot, List<string>? notes = null)
    {
        var res = new List<ActorSwap>();
        if (string.IsNullOrWhiteSpace(modRoot) || studio.Vanilla == null || !Directory.Exists(modRoot)) return res;
        foreach (var player in new[] { "Player_Child", "Player_Adult" })
        {
            var p = SwapFacts.Player(studio, modRoot, player, notes);
            if (p != null && SwapFacts.SourceOf(studio, p) is { } from) res.Add(new ActorSwap(player, from));
        }
        string packs = Path.Combine(modRoot, "romfs", "Pack", "Actor");
        if (!Directory.Exists(packs)) return res;
        var names = ActorIndex.PackNames(Directory.EnumerateFiles(packs, "*.pack.zs").Select(f => "Pack/Actor/" + Path.GetFileName(f)));
        ActorIndex? index = null;
        foreach (var actor in names)
        {
            if (ModelSwap.IsPlayer(actor)) continue;
            if (SwapFacts.Character(studio, modRoot, actor, notes) is not { } project) continue;
            index ??= ActorIndex.For(studio);
            if (SwapFacts.CharacterOf(index, project, null, actor.Contains("_Adult", StringComparison.Ordinal)) is { } from && from != actor) res.Add(new ActorSwap(actor, from));
        }
        return res;
    }
}

/// What Characters › Audio shows with its filter on: the characters' names, and the cues of their sounds.
public sealed record AudioScope(IReadOnlyList<string> Names, IReadOnlySet<string> Cues)
{
    /// "Young Link and Dampé", "Young Link, Dampé and Saria".
    public string Who => Names.Count switch
    {
        0 => "No character",
        1 => Names[0],
        _ => string.Join(", ", Names.Take(Names.Count - 1)) + " and " + Names[^1],
    };
}
