using System.Buffers.Binary;
using OotModStudio.Mods;
using OotModStudio.Restbl;

namespace OotModStudio.Sound.Audio;

public sealed class AudioWriteResult
{
    /// Romfs paths written (banks and stream files).
    public List<string> Written { get; } = [];
    /// Romfs paths of an earlier Apply no longer needed (backed up, then removed).
    public List<string> Removed { get; } = [];
    /// Sounds now playing something else.
    public int Changed { get; set; }
    /// Sounds put back to the game's own.
    public int Restored { get; set; }
    /// Unpacked size of each bank written (what the size table needs; Install works it out again from the files).
    public Dictionary<string, long> BankSizes { get; } = new(StringComparer.Ordinal);
}

/// Writes the audio editor's choices into a mod: each bank holding a changed sound is rebuilt through
/// <see cref="SoundBanks.Build"/> (names, CRCs, order and the loop list kept; the slot gets the replacement's BWAV and
/// the AMTA type and level that go with it), zstd-packed as the game packs .bars.zs; a replacement that streams gets
/// Sound/Resource/Stream/&lt;slot&gt;.bwav, written raw (the game reads stream files unpacked, and Hookshot/Ocarina Reborn
/// crash on zstd data under a name without .zs). The audio editor's sounds go on top of a voice swap in the same bank
/// (SoundBanks: the game's bank, then the voice swap's takes, then these), and a sound the last Apply changed that is
/// now Original goes back to what is under it: the voice swap's take, else the game's own. The files are recorded in
/// &lt;mod&gt;/.imports.json under "audio", so leftovers of an earlier Apply are backed up and removed. The size table
/// (RESTBL) is worked out by Install from the installed files, as for every other edit.
public static class AudioWriter
{
    public const string RecordKey = "audio";
    const string Res = "Sound/Resource/";

    /// What one slot gets: the bank's copy of the audio, the stream file (null: embedded), the AMTA type bits, and the
    /// level block (peak, RMS, loudness ×2) or just a peak.
    internal sealed record Replacement(byte[] BankBwav, byte[]? Stream, BankForm Form, bool Loops, byte[]? Levels, float? Peak);

    /// Writes every pending edit of <paramref name="model"/> (both places': the CLI and tests, which ask nothing) through
    /// the sound-bank module (<see cref="ModSoundBanks"/>), holding the mod's banks for the length of the call. The
    /// window's places hand the module their own place's edits and ask about overlaps first (MainForm.AudioEditor.cs).
    public static AudioWriteResult Apply(Studio studio, AudioEditorModel model)
    {
        if (string.IsNullOrWhiteSpace(model.ModRoot)) throw new InvalidOperationException("Pick a working mod first: the sounds are written into it.");
        _ = studio.Vanilla ?? throw new InvalidOperationException("Set the game dump in Settings first.");
        using var banks = ModSoundBanks.Open(model.ModRoot);
        return banks.Audio(studio, model, null).Commit().Audio!;
    }

    /// The replacement audio for <paramref name="slot"/>: a game sound's own (its bank copy and stream file, read from
    /// the game, not a mod), or an imported file made into the slot's format.
    internal static Replacement Materialize(Studio studio, AudioCatalog cat, AudioEntry slot, AudioPick pick, string modRoot, BankReads? reads = null)
    {
        if (pick.Cue is { } c)
        {
            var src = cat.ByCue[c];
            var e = reads != null ? SourceEntry(reads, src) : SourceEntry(studio, src);
            byte[]? stream = null;
            if (src.Streamed)
            {
                string sp = $"{Res}Stream/{c}.bwav";
                stream = studio.Vanilla!.Read(sp) ?? throw new FileNotFoundException(sp + " isn't in the game dump.");
                if (GameData.IsZstd(stream)) stream = studio.Game.Decompress(stream, sp);
                if (BwavBuilder.Crc(stream) != BwavBuilder.Crc(e.Bwav!)) throw new InvalidDataException($"{sp}: its CRC doesn't match the bank's copy.");
            }
            return new Replacement(e.Bwav!, stream, BwavBuilder.FormOf(e.Bwav!), BwavBuilder.Loops(e.Bwav!), e.Amta.AsSpan(e.DataOffset + 4, 16).ToArray(), null);
        }
        if (pick.File is { } rel)
        {
            string file = Path.IsPathRooted(rel) ? rel : Path.Combine(modRoot, rel.Replace('/', Path.DirectorySeparatorChar));
            if (!File.Exists(file)) throw new FileNotFoundException($"The imported sound {rel} isn't in the mod any more.");
            BankTally.Encode();
            var pcm = AudioImport.Read(file);
            var full = AudioImport.ToBwav(pcm, slot.Channels, slot.Loops);
            var form = AudioImport.FormFor(slot, pcm.Seconds);
            return new Replacement(BwavBuilder.BankCopy(full, form), form == BankForm.Embedded ? null : full, form, slot.Loops, null, AudioImport.Peak(full));
        }
        throw new ArgumentException("The original sound needs no replacement.");
    }

    /// The slot's AMTA (the game's) with the replacement's storage bits and level (its name, CRC, flags and layout stay).
    internal static byte[] SlotAmta(byte[] slot, Replacement r)
    {
        var a = (byte[])slot.Clone();
        uint type = AudioCatalog.TypeFor(AudioCatalog.ReadType(a), r.Form, r.Loops);
        BinaryPrimitives.WriteUInt32LittleEndian(a.AsSpan(0x2C), type);
        int data = (int)BinaryPrimitives.ReadUInt32LittleEndian(a.AsSpan(0x10));
        if (data + 4 + 16 <= a.Length)
        {
            if (r.Levels != null) r.Levels.CopyTo(a.AsSpan(data + 4));
            else if (r.Peak is { } p) BinaryPrimitives.WriteSingleLittleEndian(a.AsSpan(data + 4), p);
        }
        return a;
    }

    /// The game's entry of a sound another one is taken from, from the kept source banks (<see cref="GameBanks"/>:
    /// as many as fit a share of the RAM; it was a fixed six, which thrashed when picks came from more banks).
    internal static BarsEntry SourceEntry(Studio studio, AudioEntry src)
    {
        string path = src.Banks[0];
        return GameBanks.Source(studio, path).Find(src.Cue) ?? throw new InvalidDataException($"{src.Cue} isn't in {path}.");
    }

    /// The same, inside one change: the bank the change already read when it has it.
    internal static BarsEntry SourceEntry(BankReads reads, AudioEntry src)
    {
        string path = src.Banks[0];
        return reads.Source(path).Find(src.Cue) ?? throw new InvalidDataException($"{src.Cue} isn't in {path}.");
    }

    // ------------------------------------------------------------------ reading back

    /// The sound a slot plays in the mod, as a full BWAV: its stream file when it streams (the mod's, else the game's),
    /// else the bank's copy. Null when the bank or cue isn't there.
    public static byte[]? ReadSlot(Studio studio, string modRoot, AudioEntry slot, string? bankPath = null)
    {
        bankPath ??= slot.Banks[0];
        var bank = ModdedRomfs.Read(studio, bankPath, modRoot)?.Plain;
        if (bank == null) return null;
        var e = AudioBars.Parse(bank).Find(slot.Cue);
        if (e?.Bwav == null) return null;
        if ((e.TypeField & 1) != 0 && ModdedRomfs.Read(studio, $"{Res}Stream/{slot.Cue}.bwav", modRoot)?.Plain is { } s) return s;
        return e.Bwav;
    }

    /// Reads what <see cref="Apply"/> wrote and checks it: every bank holding an applied sound has the vanilla bank's
    /// names, CRCs and order; each applied slot plays what the last Apply wrote for it (the same BWAV as the source's,
    /// or for an imported file a sound of the slot's channels and looping); a streamed slot's bank copy and stream
    /// file share a CRC; no stream file is zstd. Returns problems.
    public static List<string> Check(Studio studio, AudioEditorModel model) => Check(new BankReads(studio), model);

    /// The same check inside one change (<see cref="BankReads"/>; SoundBankLease.CheckAudio, while the banks are
    /// still held). Only the applied sounds are checked, each against what the last Apply wrote for it
    /// (<see cref="AudioEditorModel.AppliedPickOf"/>): a pick still waiting for its own place's Apply isn't in the
    /// banks yet, and checking it reported "its audio isn't X's" after a good write (AUD-N1). The sounds are taken
    /// bank by bank: the mod's bank and the game's are each read once per bank (it was once per sound, about 200
    /// unpackings of Player_Child for 100 of Link's voice picks, AUD-P2).
    internal static List<string> Check(BankReads reads, AudioEditorModel model)
    {
        var studio = reads.Studio;
        var problems = new List<string>();
        var cat = model.Catalog;
        var applied = model.Applied.Where(c => cat.ByCue.ContainsKey(c) && !model.AppliedPickOf(c).IsOriginal)
            .Select(c => cat.ByCue[c]).OrderBy(e => e.Cue, StringComparer.Ordinal).ToList();
        foreach (var bankPath in applied.SelectMany(e => e.Banks).Distinct(StringComparer.Ordinal).OrderBy(b => b, StringComparer.Ordinal))
        {
            var mine = reads.Mod(model.ModRoot, bankPath);
            var game = reads.Game(bankPath);
            if (mine.Error is { } bad) { problems.Add($"{bankPath}: the mod's copy couldn't be read as a sound bank ({bad.Message})"); continue; }
            // no copy in the mod: the game's own plays (a pick with the same audio as the slot's leaves none)
            var bars = mine.Bars ?? game.Bars;
            var byName = mine.ByName ?? game.ByName;
            if (!bars.Entries.Select(x => (x.Name, x.Crc)).SequenceEqual(game.Bars.Entries.Select(x => (x.Name, x.Crc)))) problems.Add($"{bankPath}: names, CRCs or order changed");
            foreach (var slot in applied.Where(e => e.Banks.Contains(bankPath)))
            {
                var e = byName.GetValueOrDefault(slot.Cue);
                if (e?.Bwav == null) { problems.Add($"{slot.Cue}: missing in {bankPath}"); continue; }
                var pick = model.AppliedPickOf(slot.Cue);
                if (pick.Cue is { } c)
                {
                    var src = cat.ByCue.TryGetValue(c, out var from) ? SourceEntry(reads, from) : null;
                    if (src?.Bwav == null || !AudioBars.SameAudio(e.Bwav, src.Bwav)) problems.Add($"{slot.Cue}: its audio isn't {c}'s");
                }
                else if (BwavBuilder.Channels(e.Bwav) != slot.Channels || BwavBuilder.Loops(e.Bwav) != slot.Loops) problems.Add($"{slot.Cue}: the imported sound doesn't fit the slot");
                if ((e.TypeField & 1) != 0)
                {
                    string f = Path.Combine(model.ModRoot, "romfs", "Sound", "Resource", "Stream", slot.Cue + ".bwav");
                    if (!File.Exists(f)) problems.Add($"{slot.Cue}: stream file missing");
                    else
                    {
                        var s = File.ReadAllBytes(f);
                        if (GameData.IsZstd(s)) problems.Add($"{slot.Cue}: the stream file is zstd (Hookshot and Ocarina Reborn would crash)");
                        else if (BwavBuilder.Crc(s) != BwavBuilder.Crc(e.Bwav)) problems.Add($"{slot.Cue}: the bank's copy and the stream file don't match");
                    }
                }
            }
        }
        return problems;
    }
}
