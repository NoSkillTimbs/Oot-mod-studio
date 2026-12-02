using System.IO.Hashing;
using OotModStudio.Sound;

namespace OotModStudio.Mods;

/// A sound bank merged from several mods' copies: the bank's bytes (not compressed), the cues each mod changes
/// against the game's bank, and the cues a mod lost because a higher mod changed the same cue differently.
public sealed record SoundBankMerged(byte[] Plain, IReadOnlyList<(string Mod, IReadOnlyList<string> Cues)> Changes, IReadOnlyList<PlanLoss> Losses);

/// The install's merge of a sound bank (Sound/Resource/&lt;Name&gt;.bars.zs) that more than one mod ships. Three-way
/// against the game's bank, per cue (a cue is one named sound: its AMTA record and, when the bank holds it, its BWAV):
///   - a cue whose record or sound differs from the game's in a mod's copy is that mod's change; a cue the game's bank
///     doesn't have is added;
///   - changes are applied lowest mod first; a cue two mods change differently is the higher mod's, and the lower
///     mod's loss is recorded by cue name;
///   - a cue a mod's copy doesn't have stays the game's (a bank is never made smaller by the merge).
/// Only the public bank reader and writer are used (<see cref="BarsFile"/>). A copy whose loop table or tail differs
/// from the game's can't be merged per cue (those parts are per bank): <see cref="Merge"/> throws
/// <see cref="InvalidDataException"/> and the install falls back to the whole bank of the highest mod.
/// The streams (Sound/Resource/Stream/&lt;cue&gt;.bwav) are files of their own and stay decided per file.
public static class SoundBankMerge
{
    public static bool IsBank(string romfsPath) => romfsPath.EndsWith(".bars.zs", StringComparison.OrdinalIgnoreCase) || romfsPath.EndsWith(".bars", StringComparison.OrdinalIgnoreCase);

    static string Sig(BarsEntry e)
    {
        var h = new XxHash64();
        h.Append(e.Amta);
        h.Append([(byte)(e.Bwav == null ? 0 : 1)]);
        if (e.Bwav != null) h.Append(e.Bwav);
        return Convert.ToHexString(h.GetCurrentHash());
    }

    /// The cues a mod's copy changes against the game's bank (by name), with what each is now.
    static List<(BarsEntry Entry, string Sig)> Changed(BarsFile game, Dictionary<string, string> gameSig, BarsFile mod)
    {
        var res = new List<(BarsEntry, string)>();
        foreach (var e in mod.Entries)
        {
            string sig = Sig(e);
            if (gameSig.TryGetValue(e.Name, out var g) && g == sig) continue;
            res.Add((e, sig));
        }
        return res;
    }

    /// Merges the mods' copies (<paramref name="modPlain"/>, load order, the highest first) with the game's bank.
    /// All inputs are the bank's bytes, not compressed.
    public static SoundBankMerged Merge(string rel, byte[] gamePlain, IReadOnlyList<byte[]> modPlain, IReadOnlyList<string> modNames)
    {
        var result = BarsFile.Parse(gamePlain);
        var game = BarsFile.Parse(gamePlain);
        var gameSig = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var e in game.Entries) gameSig[e.Name] = Sig(e);
        bool byCrc = true;
        for (int i = 1; i < game.Entries.Count && byCrc; i++) byCrc = game.Entries[i - 1].Crc <= game.Entries[i].Crc;

        var touched = new Dictionary<string, (string Mod, string Sig)>(StringComparer.Ordinal);
        var losses = new List<PlanLoss>();
        var changes = new (string, IReadOnlyList<string>)[modPlain.Count];
        for (int i = modPlain.Count - 1; i >= 0; i--)
        {
            var mod = BarsFile.Parse(modPlain[i]);
            if (!mod.Bars.LoopSection.AsSpan().SequenceEqual(game.Bars.LoopSection) || !mod.Bars.Tail.AsSpan().SequenceEqual(game.Bars.Tail))
                throw new InvalidDataException($"{modNames[i]}'s copy of {rel} changes the bank's loop table or tail, which can't be merged per sound");
            var mine = Changed(game, gameSig, mod);
            foreach (var (e, sig) in mine)
            {
                if (touched.TryGetValue(e.Name, out var prev) && prev.Mod != modNames[i] && prev.Sig != sig)
                {
                    for (int k = 0; k < losses.Count; k++)
                        if (losses[k].What == e.Name) losses[k] = losses[k] with { To = modNames[i] };
                    losses.Add(new PlanLoss(prev.Mod, e.Name, modNames[i]));
                }
                touched[e.Name] = (modNames[i], sig);
                int at = result.Entries.FindIndex(x => x.Name == e.Name);
                if (at >= 0) result.Entries[at] = e;
                else
                {
                    // a new cue: at its place by name hash when the bank is kept in that order (the game's are), else last
                    int before = byCrc ? result.Entries.FindIndex(x => x.Crc > e.Crc) : -1;
                    result.Entries.Insert(before < 0 ? result.Entries.Count : before, e);
                }
            }
            changes[i] = (modNames[i], mine.Select(x => x.Entry.Name).ToList());
        }
        return new SoundBankMerged(result.Write(), changes, losses);
    }

    /// The cues each losing copy changes (against the game's bank) that the winner's copy (<paramref name="modPlain"/>[0])
    /// doesn't have the same way: what installing the winner's bank whole leaves out.
    public static List<PlanLoss> LostWhole(byte[] gamePlain, IReadOnlyList<byte[]> modPlain, IReadOnlyList<string> modNames)
    {
        var game = BarsFile.Parse(gamePlain);
        var gameSig = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var e in game.Entries) gameSig[e.Name] = Sig(e);
        var win = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var e in BarsFile.Parse(modPlain[0]).Entries) win[e.Name] = Sig(e);
        var lost = new List<PlanLoss>();
        for (int i = 1; i < modPlain.Count; i++)
            foreach (var (e, sig) in Changed(game, gameSig, BarsFile.Parse(modPlain[i])))
                if (!(win.TryGetValue(e.Name, out var w) && w == sig)) lost.Add(new PlanLoss(modNames[i], e.Name, modNames[0]));
        return lost;
    }
}
