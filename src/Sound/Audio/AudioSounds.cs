namespace OotModStudio.Sound.Audio;

/// Decoded sounds (16-bit WAVs) kept for the players: the Voices ▶ (<see cref="VoicePreview"/>) and the Audio tab
/// (<see cref="AudioSounds"/>) share it, so a voice clip played in both is held in one budget, not two (they used to
/// keep 64 MB and 32 MB each). Least recently used out first; the budget is a share of the RAM (16 to 64 MB).
public static class WavCache
{
    static readonly long Limit = Workspace.Throttle.MemoryBudget(128, 16L << 20, 64L << 20);
    static readonly object Gate = new();
    static readonly Dictionary<string, LinkedListNode<(string Key, byte[] Wav)>> ByKey = new(StringComparer.Ordinal);
    static readonly LinkedList<(string Key, byte[] Wav)> Order = new();
    static long _bytes;

    public static byte[]? Find(string key)
    {
        lock (Gate)
        {
            if (!ByKey.TryGetValue(key, out var n)) return null;
            Order.Remove(n); Order.AddFirst(n);
            return n.Value.Wav;
        }
    }

    public static void Keep(string key, byte[] wav)
    {
        if (wav.Length > Limit) return;
        lock (Gate)
        {
            if (ByKey.TryGetValue(key, out var had)) { Order.Remove(had); _bytes -= had.Value.Wav.Length; }
            ByKey[key] = Order.AddFirst((key, wav));
            _bytes += wav.Length;
            while (_bytes > Limit && Order.Last is { } old)
            {
                Order.RemoveLast();
                ByKey.Remove(old.Value.Key);
                _bytes -= old.Value.Wav.Length;
            }
        }
    }

    /// The cached WAV for <paramref name="key"/>, else made (outside the lock: a long track takes a moment) and kept.
    public static byte[]? Get(string key, Func<byte[]?> make)
    {
        if (Find(key) is { } hit) return hit;
        var wav = make();
        if (wav != null) Keep(key, wav);
        return wav;
    }
}

/// The audio editor's sounds as WAV files, for the Play buttons and the player bar: a slot as the game has it
/// (Original), as the working mod has it, a pick (another game sound, or an imported file). Decoding a long music
/// track takes a moment: call these off the UI thread. Decoded sounds are kept in <see cref="WavCache"/>.
public static class AudioSounds
{
    /// The slot's sound as the game has it.
    public static byte[]? Original(Studio studio, AudioEntry e) => Slot(studio, e, null);

    /// The slot's sound as <paramref name="modRoot"/> has it (null: as the game has it).
    public static byte[]? Slot(Studio studio, AudioEntry e, string? modRoot)
    {
        string key = $"slot|{e.Cue}|{Mods.ModdedRomfs.Stamp(studio, e.Banks[0], modRoot)}|{Mods.ModdedRomfs.Stamp(studio, $"Sound/Resource/Stream/{e.Cue}.bwav", modRoot)}";
        return WavCache.Get(key, () => AudioWriter.ReadSlot(studio, modRoot ?? "", e) is { } bwav ? ToWav(bwav) : null);
    }

    /// What a pick plays: another game sound as the game has it, or an imported file made into the slot's format
    /// (so it plays as it will in the game: the slot's channels, 48 kHz, DSP-ADPCM).
    public static byte[]? Pick(Studio studio, AudioCatalog cat, AudioEntry slot, AudioPick pick, string modRoot)
    {
        if (pick.IsOriginal) return Original(studio, slot);
        if (pick.Cue is { } c) return cat.ByCue.TryGetValue(c, out var src) ? Original(studio, src) : null;
        string file = Path.IsPathRooted(pick.File!) ? pick.File! : Path.Combine(modRoot, pick.File!.Replace('/', Path.DirectorySeparatorChar));
        if (!File.Exists(file)) return null;
        var fi = new FileInfo(file);
        string key = $"file|{fi.FullName}|{fi.LastWriteTimeUtc.Ticks}|{fi.Length}|{slot.Channels}|{slot.Loops}";
        return WavCache.Get(key, () => ToWav(AudioImport.ToBwav(AudioImport.Read(file), slot.Channels, slot.Loops)));
    }

    /// What the selected sound's current choice plays (the player bar): its pick; with the pick Original, what is under
    /// the audio editor in the mod: the voice swap's take or the mod's own sound (it played the game's
    /// sound while the game played Dampé's), and for a sound the audio editor applied and is putting back, the voice
    /// swap's take if there is one, else the game's.
    public static byte[]? Choice(Studio studio, AudioEditorModel model, AudioEntry slot)
    {
        var pick = model.PickOf(slot.Cue);
        if (!pick.IsOriginal) return Pick(studio, model.Catalog, slot, pick, model.ModRoot);
        if (string.IsNullOrWhiteSpace(model.ModRoot)) return Original(studio, slot);
        if (!model.Applied.Contains(slot.Cue)) return Slot(studio, slot, model.ModRoot);
        if (model.VoiceTakes.TryGetValue(slot.Cue, out var take) && take.IndexOf('|') is int bar and > 0
            && model.Catalog.ByCue.TryGetValue(take[(bar + 1)..], out var clip)) return Original(studio, clip);
        return Original(studio, slot);
    }

    /// What a row's button plays: ▷ the pick; ▶ the original, and for a sound left Original what the game will play
    /// in its place with this mod (<see cref="Choice"/>: the voice swap's take, or the mod's own sound).
    /// ▶ on an Original pick played the game's clip while the game played the voice swap's.
    public static byte[]? Row(Studio studio, AudioEditorModel model, AudioEntry slot, AudioPick pick) =>
        pick.IsOriginal && model.PickOf(slot.Cue).IsOriginal ? Choice(studio, model, slot) : Pick(studio, model.Catalog, slot, pick, model.ModRoot);

    public static byte[] ToWav(byte[] bwav)
    {
        var (pcm, ch, rate) = DspAdpcm.Decode(bwav);
        return DspAdpcm.ToWav(pcm, ch, rate);
    }
}
