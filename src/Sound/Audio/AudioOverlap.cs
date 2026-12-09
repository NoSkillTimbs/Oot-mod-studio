namespace OotModStudio.Sound.Audio;

/// One sound a change would alter that someone else already set in the mod.
/// <param name="Cue">the game's cue</param>
/// <param name="Name">its name in the list ("Young Link: Jump #1")</param>
/// <param name="Owner">who set what plays now (<see cref="AudioOrigin"/>): the Audio tab, Characters, the voice swap,
/// the mod's own files, or null (an earlier version: unknown)</param>
/// <param name="Now">what it plays now, in words ("File: hah.ogg", "Zora's Domain (Music · Places and themes)",
/// "Dampé's voice: NV_Dampe_Angry01")</param>
/// <param name="Would">what the change would make it play, in words</param>
public sealed record AudioClash(string Cue, string Name, string? Owner, string Now, string Would);

/// What the user answered about the clashes: replace the other's sounds, keep them (change only the rest), or
/// write nothing.
public enum OverlapAnswer { Replace, Keep, Cancel }

/// Finds the sounds a change would alter that the mod already plays because of someone else (the user's rule: "if a
/// change made in Characters alters something that is in the Audio tab, warn and confirm", and the other way round),
/// and words the one question. Used by the sound-bank module (<see cref="ModSoundBanks"/>), which reads what the mod
/// holds (<see cref="ISoundsInMod"/>) and decides with the answer. Who set a sound:
///  * the Audio tab or Characters: .audio-choices.json (<see cref="AudioChoiceSet"/>);
///  * the voice swap: its takes (.voice-applied.json). From Characters they are its own (the voice swap is a part of
///    Characters); from the Audio tab they are "the voice swap's";
///  * the mod's own files: the mod's bank plays something else than the game's sound and no record claims it (a bank
///    the mod brought, or a voice swap from before its takes were kept);
///  * an earlier version: applied by a version that kept no origin; asked about only when the mod's sound differs
///    from the game's.
public static class AudioOverlap
{
    /// The clashes of an audio editor Apply from <paramref name="origin"/>'s place: each sound that place changed
    /// since the last Apply (pending, or of unknown place) whose new pick differs from what the mod plays, where what
    /// the mod plays was set by the other place, by an earlier version (and differs from the game's), from the Audio
    /// tab by the voice swap, or by the mod's own files.
    public static List<AudioClash> ForAudioApply(AudioEditorModel model, string origin, ISoundsInMod inMod)
    {
        var res = new List<AudioClash>();
        var plan = AudioApplyPlan.For(model, origin);
        foreach (var cue in plan.InScope)
        {
            if (!model.Catalog.ByCue.TryGetValue(cue, out var e)) continue;
            var pick = model.PickOf(cue);
            var applied = model.AppliedPickOf(cue);
            if (pick == applied) continue;   // back to what the mod has: nothing changes there
            string would = Text(model.Catalog, pick);
            if (model.Applied.Contains(cue))
            {
                string? owner = model.AppliedOriginOf(cue);
                if (owner == origin) continue;
                if (owner == null && !e.Banks.Any(b => inMod.DiffersFromGame(b, cue))) continue;
                res.Add(new AudioClash(cue, NameOf(e), owner, Text(model.Catalog, applied), would));
            }
            else if (pick.IsOriginal) continue;   // nothing of the audio editor's there to put back
            else if (e.Banks.Any(b => inMod.VoiceOwns(b, cue)))
            {
                if (origin == AudioOrigin.Characters) continue;   // the voice swap is Characters' own
                string now = inMod.VoiceTakes.TryGetValue(cue, out var take) ? VoiceText(take) : "the voice swap's take";
                res.Add(new AudioClash(cue, NameOf(e), AudioOrigin.VoiceSwap, now, would));
            }
            else if (e.Banks.Any(b => inMod.DiffersFromGame(b, cue)))
                res.Add(new AudioClash(cue, NameOf(e), AudioOrigin.Mod, "the mod's own sound", would));
        }
        return res;
    }

    /// The older form (no bank reads: <paramref name="differsFromGame"/> answers for a sound of an earlier version;
    /// no sound counts as the mod's own).
    public static List<AudioClash> ForAudioApply(AudioEditorModel model, string origin, IReadOnlyDictionary<string, string> voiceTakes, Func<string, bool> differsFromGame) =>
        ForAudioApply(model, origin, new OlderFacts(voiceTakes, differsFromGame, model));

    /// The clashes of a voice swap (from Characters) that would write <paramref name="voiceCues"/> into
    /// <paramref name="bankPath"/>: those the mod plays from the Audio tab (or from an earlier version, when it differs
    /// from the game's), and those the mod's own files set (not a take of an earlier voice swap).
    public static List<AudioClash> ForVoiceApply(AudioChoiceSet set, AudioCatalog? cat, string? bankPath, IEnumerable<string> voiceCues, string voiceName, ISoundsInMod inMod)
    {
        var res = new List<AudioClash>();
        foreach (var cue in voiceCues.Distinct(StringComparer.Ordinal).OrderBy(c => c, StringComparer.Ordinal))
        {
            var e = cat?.ByCue.GetValueOrDefault(cue);
            if (set.Applied.Contains(cue))
            {
                var from = set.AppliedFrom.GetValueOrDefault(cue);
                string? owner = from?.From;
                if (owner == AudioOrigin.Characters) continue;
                if (owner == null && bankPath != null && !inMod.DiffersFromGame(bankPath, cue)) continue;
                var pick = from?.Pick ?? set.Sounds.GetValueOrDefault(cue)?.Pick ?? AudioPick.Original;
                res.Add(new AudioClash(cue, e != null ? NameOf(e) : cue, owner, Text(cat, pick), $"{voiceName}'s voice"));
            }
            else if (bankPath != null && !inMod.VoiceOwns(bankPath, cue) && inMod.DiffersFromGame(bankPath, cue))
                res.Add(new AudioClash(cue, e != null ? NameOf(e) : cue, AudioOrigin.Mod, "the mod's own sound", $"{voiceName}'s voice"));
        }
        return res;
    }

    /// The older form (no bank: nothing counts as the mod's own; <paramref name="differsFromGame"/> answers for a
    /// sound of an earlier version).
    public static List<AudioClash> ForVoiceApply(AudioChoiceSet set, AudioCatalog? cat, IEnumerable<string> voiceCues, string voiceName, Func<string, bool> differsFromGame)
    {
        var res = new List<AudioClash>();
        foreach (var c in ForVoiceApply(set, cat, "", voiceCues, voiceName, new FixedSoundsInMod(null, differsFromGame)))
            if (c.Owner != AudioOrigin.Mod) res.Add(c);
        return res;
    }

    /// "Keep the other's": every clashing sound back to what the mod plays (nothing pending), so the Apply writes
    /// only the rest.
    public static void Keep(AudioEditorModel model, IEnumerable<AudioClash> clashes)
    {
        foreach (var c in clashes) model.KeepApplied(c.Cue);
    }

    /// The owners of <paramref name="clashes"/>, each once, in a stable order.
    public static List<string?> Owners(IEnumerable<AudioClash> clashes) =>
        clashes.Select(c => c.Owner).Distinct().OrderBy(o => o switch { AudioOrigin.AudioTab => 0, AudioOrigin.Characters => 1, AudioOrigin.VoiceSwap => 2, AudioOrigin.Mod => 3, _ => 4 }).ToList();

    /// "the Audio tab", "the Audio tab and the voice swap", "Characters, the voice swap and an earlier version"
    /// (review AUD-UI1: it said "the other tab" for mixed owners).
    public static string OwnersText(IEnumerable<AudioClash> clashes)
    {
        var names = Owners(clashes).Select(AudioOrigin.Name).ToList();
        return names.Count switch { 0 => "someone else", 1 => names[0], _ => string.Join(", ", names.Take(names.Count - 1)) + " and " + names[^1] };
    }

    /// The Keep button, worded the same way for every owner: "Keep the Audio tab's sounds", "Keep Characters' sounds",
    /// "Keep the voice swap's takes", "Keep the mod's own sounds", "Keep the earlier sounds"; mixed owners: "Keep what's there".
    public static string KeepLabel(IEnumerable<AudioClash> clashes) => Owners(clashes) switch
    {
        [AudioOrigin.AudioTab] => "Keep the Audio tab's sounds",
        [AudioOrigin.Characters] => "Keep Characters' sounds",
        [AudioOrigin.VoiceSwap] => "Keep the voice swap's takes",
        [AudioOrigin.Mod] => "Keep the mod's own sounds",
        [null] => "Keep the earlier sounds",
        _ => "Keep what's there",
    };

    /// The question's title: "Sounds the Audio tab set", "Sounds set from Characters", "Sounds the voice swap set",
    /// "Sounds the mod already has", "Sounds an earlier version set"; mixed: "Sounds already changed".
    public static string Title(IEnumerable<AudioClash> clashes) => Owners(clashes) switch
    {
        [AudioOrigin.AudioTab] => "Sounds the Audio tab set",
        [AudioOrigin.Characters] => "Sounds set from Characters",
        [AudioOrigin.VoiceSwap] => "Sounds the voice swap set",
        [AudioOrigin.Mod] => "Sounds the mod already has",
        [null] => "Sounds an earlier version set",
        _ => "Sounds already changed",
    };

    /// The log's line: "Audio: 3 sound(s) set by the Audio tab and the voice swap would change: Keep".
    public static string LogLine(string what, IReadOnlyList<AudioClash> clashes, OverlapAnswer answer) =>
        $"{what}: {clashes.Count} sound{(clashes.Count == 1 ? "" : "s")} set by {OwnersText(clashes)} would change: {answer}";

    /// The warning's words: what the change is, each clashing sound with what plays now and who set it (eight at
    /// most, then "and N more"), and the question.
    public static string Message(IReadOnlyList<AudioClash> clashes, string fromTab, string modName)
    {
        var sb = new System.Text.StringBuilder();
        bool one = clashes.Count == 1;
        string them = OwnersText(clashes);
        sb.Append($"This change from {fromTab} alters {(one ? "a sound" : $"{clashes.Count:N0} sounds")} that {them} already set in “{modName}”:\r\n\r\n");
        foreach (var c in clashes.Take(8))
            sb.Append($"  •  {c.Name}: now plays {c.Now}, set by {AudioOrigin.Name(c.Owner)}. This change: {c.Would}.\r\n");
        if (clashes.Count > 8) sb.Append($"  …and {clashes.Count - 8:N0} more\r\n");
        sb.Append($"\r\nReplace {(one ? "it" : "them")}, or keep what {them} set and change only the rest?");
        return sb.ToString();
    }

    /// "Jump #1 (Young Link)": the list's name with its group, which says whose it is.
    static string NameOf(AudioEntry e) => $"{e.Name} ({e.Group})";

    internal static string Text(AudioCatalog? cat, AudioPick p)
    {
        if (p.IsOriginal) return "the game's own sound";
        if (p.File != null) return "the file " + Path.GetFileName(p.File);
        return cat != null && cat.ByCue.TryGetValue(p.Cue!, out var e) ? $"“{e.Name}” ({e.Group})" : p.Cue!;
    }

    /// "bank|clip" (as .voice-applied.json keeps a take) in words: "Dampé's voice (NV_Dampe_Angry01)".
    public static string VoiceText(string take)
    {
        int bar = take.IndexOf('|');
        string bank = bar > 0 ? AudioCatalog.BankName(take[..bar]) : "";
        string clip = bar > 0 ? take[(bar + 1)..] : take;
        return bank.Length > 0 ? $"{VoiceNames.Voice(bank)}'s voice ({clip})" : clip;
    }

    /// The older scans' facts: the voice takes given, and <paramref name="differs"/> only for a sound applied by an
    /// earlier version (no sound is the mod's own).
    sealed class OlderFacts(IReadOnlyDictionary<string, string> takes, Func<string, bool> differs, AudioEditorModel model) : ISoundsInMod
    {
        public IReadOnlyDictionary<string, string> VoiceTakes => takes;
        public bool VoiceOwns(string bankPath, string cue) => takes.ContainsKey(cue);
        public bool DiffersFromGame(string bankPath, string cue) => model.Applied.Contains(cue) && differs(cue);
    }
}
