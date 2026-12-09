using OotModStudio.Mods;
using OotModStudio.Restbl;
using OotModStudio.Sound.Audio;

namespace OotModStudio.Sound;

/// What one cue of a bank plays: its AMTA, its bank copy of the audio and, when it streams, the stream file
/// (Sound/Resource/Stream/&lt;cue&gt;.bwav, written raw).
public sealed record BankTake(byte[] Amta, byte[] Bwav, byte[]? Stream);

/// What <see cref="SoundBanks.Build"/> did to one bank.
public sealed class BankBuild
{
    public required string BankPath { get; init; }
    /// The mod holds the bank now (false: it is the game's own, and any copy the mod had was removed).
    public bool InMod { get; set; }
    /// Unpacked size of the bank (what the size table needs; Install works it out again from the files).
    public long Size { get; set; }
    /// Cues that play the voice swap's take, and the audio editor's sound.
    public HashSet<string> VoiceCues { get; } = new(StringComparer.Ordinal);
    public HashSet<string> AudioCues { get; } = new(StringComparer.Ordinal);
    /// Stream files written for the voice swap's takes and for the audio editor's sounds (romfs paths).
    public List<string> VoiceStreams { get; } = [];
    public List<string> AudioStreams { get; } = [];
    /// Romfs paths taken out of the mod (backed up): the bank when it is the game's own again, stream files no cue
    /// of either editor needs.
    public List<string> Removed { get; } = [];
}

/// The one step that writes a sound bank (Sound/Resource/*.bars.zs) into a mod. Two editors change cues of the same
/// banks: the voice swap (Swap model › Voices: Link's voice cues in Player_Child/Adult, or an NPC's NV_ bank) and the
/// audio editor (Characters › Audio: any sound, Link's and the NPCs' voices among them). They compose here, in this
/// fixed order:
///   1. the game's bank. A cue neither editor owns keeps the mod's own copy (an edit made elsewhere stays);
///   2. the voice swap's takes (<see cref="VoiceSwap"/>, stored in &lt;mod&gt;/.voice-applied.json);
///   3. the audio editor's sounds (<see cref="AudioWriter"/>, stored in &lt;mod&gt;/.audio-choices.json "applied"). A cue
///      picked in both plays the audio editor's sound; when that is reset, the voice swap's take comes back.
/// Each writer passes its own layer and the cues it owns (or owned last time); the other layer comes from what the other
/// stored (<see cref="VoiceSwap.LayerInMod"/>, <see cref="AudioLayerInMod"/>). So an Audio Apply keeps a voice swap, a
/// voice swap keeps the audio editor's sounds, and switching the voice off takes the voice out but leaves the sounds.
/// The bank is written zstd-packed, as the game packs it, or removed (backed up) when it is the game's own again; a
/// stream file is written raw for a cue that streams from a layer (Hookshot and Ocarina Reborn crash on zstd data
/// under a name without .zs), and removed when an owned cue no longer needs one (the game's own stream plays).
/// Since 1.5.3 (review 3, card 2) only the sound-bank module (<see cref="ModSoundBanks"/>) calls <see cref="Build"/>,
/// with the mod's banks held: one writer per mod, and each bank built once per change.
public static class SoundBanks
{
    const string Res = "Sound/Resource/";

    public static string StreamPath(string cue) => $"{Res}Stream/{cue}.bwav";

    /// The same build inside one change (<see cref="BankReads"/>, candidate 6): the game's bank comes from the
    /// change's reads (unpacked and parsed once for the scan, the layers, this build and the check; it was unpacked
    /// here again and parsed twice), and so does the mod's copy. The bytes written are the same as before
    /// (SoundBankParseOnceGameTests' golden).
    internal static BankBuild Build(BankReads reads, ModTarget mod, string bankPath,
                                    IReadOnlyDictionary<string, BankTake> voice, IReadOnlyDictionary<string, BankTake> audio, IEnumerable<string> owned)
    {
        var studio = reads.Studio;
        var gameBank = reads.Game(bankPath);
        BankTally.Build(bankPath);
        var vanPlain = gameBank.Plain;
        var game = gameBank.Bars;
        var gameByName = gameBank.ByName;
        var result = new BankBuild { BankPath = bankPath };

        // the mod's copy, unless it isn't this game's bank (other cues, or another order): then the game's.
        // Taken from the reads: its entries are changed in place below, and its file is about to be written
        AudioBars? bars = null;
        var mine = reads.TakeMod(mod.Root, bankPath);
        mine.ThrowIfUnreadFile();
        if (mine.Bars is { } had && had.Entries.Select(e => (e.Name, e.Crc)).SequenceEqual(game.Entries.Select(e => (e.Name, e.Crc)))) bars = had;
        bars ??= game.Copy();   // entries of its own (the game's are shared by the whole change)

        var mineOwned = owned.ToHashSet(StringComparer.Ordinal);
        var finalTake = new Dictionary<string, BankTake?>(StringComparer.Ordinal);
        foreach (var e in bars.Entries)
        {
            if (audio.TryGetValue(e.Name, out var a)) { Put(e, a); result.AudioCues.Add(e.Name); finalTake[e.Name] = a; }
            else if (voice.TryGetValue(e.Name, out var v)) { Put(e, v); result.VoiceCues.Add(e.Name); finalTake[e.Name] = v; }
            else if (mineOwned.Contains(e.Name) && gameByName.TryGetValue(e.Name, out var g))
            {
                e.Amta = (byte[])g.Amta.Clone();
                e.Bwav = g.Bwav;
                finalTake[e.Name] = null;
            }
        }

        var plain = bars.Write();
        result.Size = plain.Length;
        if (plain.AsSpan().SequenceEqual(vanPlain))
        {
            if (Remove(reads, mod, bankPath)) result.Removed.Add(bankPath);
        }
        else
        {
            BankTally.Pack();
            var packed = studio.Game.Compress(plain, bankPath);
            if (!studio.Game.Decompress(packed, bankPath).AsSpan().SequenceEqual(plain)) throw new InvalidDataException($"{bankPath}: the packed bank doesn't unpack to the rebuilt one.");
            WriteIfChanged(reads, mod, bankPath, packed);
            result.InMod = true;
        }

        // stream files: a layer's when its take streams, else none of ours (the game's own plays)
        foreach (var (cue, take) in finalTake.OrderBy(kv => kv.Key, StringComparer.Ordinal))
        {
            string rel = StreamPath(cue);
            if (take?.Stream is { } data && result.InMod)
            {
                if (GameData.IsZstd(data)) throw new InvalidDataException($"{cue}: a stream file must be stored raw, not zstd.");
                WriteIfChanged(reads, mod, rel, data);
                (result.AudioCues.Contains(cue) ? result.AudioStreams : result.VoiceStreams).Add(rel);
            }
            else if (Remove(reads, mod, rel)) result.Removed.Add(rel);
        }
        return result;
    }

    static void Put(BarsEntry e, BankTake t)
    {
        e.Amta = (byte[])t.Amta.Clone();
        e.Bwav = t.Bwav;
    }

    internal static Dictionary<string, BarsEntry> ByName(AudioBars bars) =>
        bars.Entries.GroupBy(x => x.Name, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);

    static bool Holds(string full, byte[] data) =>
        File.Exists(full) && new FileInfo(full).Length == data.Length && File.ReadAllBytes(full).AsSpan().SequenceEqual(data);

    /// Writes the file unless the mod already has these bytes. A write is counted on the change
    /// (<see cref="BankReads.FilesChanged"/>, AUD-N2), also one that threw once the file was in place (a listener of
    /// ModWrites.Changed threw): what counts is whether the mod's files moved.
    static void WriteIfChanged(BankReads? reads, ModTarget mod, string rel, byte[] data)
    {
        string full = mod.FileFor(rel);
        if (Holds(full, data)) return;
        try { ModWrites.WriteRaw(mod, rel, data); }
        catch
        {
            bool there;
            try { there = Holds(full, data); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { there = true; }   // can't tell: count it
            if (there) reads?.FileChanged();
            throw;
        }
        reads?.FileChanged();
    }

    /// Takes the mod's copy of the file out (backed up). True when it had one. Counted like a write.
    static bool Remove(BankReads reads, ModTarget mod, string rel)
    {
        string full = mod.FileFor(rel);
        bool had = File.Exists(full);
        bool gone;
        try { gone = ModWrites.Remove(mod, rel) != null; }
        catch
        {
            if (had && !File.Exists(full)) reads.FileChanged();
            throw;
        }
        if (gone) reads.FileChanged();
        return gone;
    }

    /// The target for a mod folder (its root, the folder holding romfs).
    public static ModTarget Target(string modRoot)
    {
        string root = Path.GetFullPath(modRoot).TrimEnd('\\', '/');
        return new ModTarget(Path.GetFileName(root), root);
    }

    /// The same layer inside one change: the mod's bank from the change's reads (read once), and
    /// <paramref name="applied"/> as the change holds it (a voice swap letting go of sounds passes the list without
    /// them, before the records say so).
    internal static Dictionary<string, BankTake> AudioLayerInMod(BankReads reads, string modRoot, string bankPath, IReadOnlyCollection<string> applied)
    {
        var layer = new Dictionary<string, BankTake>(StringComparer.Ordinal);
        if (applied.Count == 0) return layer;
        var mine = reads.Mod(modRoot, bankPath);
        mine.ThrowIfUnreadFile();
        if (mine.Bars is not { } bars) return layer;
        var set = applied.ToHashSet(StringComparer.Ordinal);
        foreach (var e in bars.Entries)
        {
            if (!set.Contains(e.Name) || layer.ContainsKey(e.Name)) continue;
            if (TakeInMod(modRoot, e) is { } take) layer[e.Name] = take;
        }
        return layer;
    }

    /// One cue as the mod's bank holds it, with the mod's stream file when it streams (null: it has no audio).
    internal static BankTake? TakeInMod(string modRoot, BarsEntry e)
    {
        if (e.Bwav == null) return null;
        byte[]? stream = null;
        if ((e.TypeField & 1) != 0 && ModdedRomfs.Override(modRoot, StreamPath(e.Name)) is { } s) stream = File.ReadAllBytes(s);
        return new BankTake(e.Amta, e.Bwav, stream);
    }
}
