using OotModStudio.Mods;
using OotModStudio.Sound.Audio;
using OotModStudio.Workspace;

namespace OotModStudio.Sound;

/// The sound-bank module (architecture review 3, card 2): one owner for the Sound/Resource/*.bars.zs banks of a mod.
/// Three places change them: the voice swap (Characters › Swap model › Voices, and the swap's voice step), Characters
/// › Audio and the Audio tab. Each used to rebuild the banks from its own view of the mod, with the overlap question
/// bolted on at its own Apply (review AUD-C1, AUD-C4/GUI-C1, AUD-B1). Now each only hands this module its choices:
///  * what each bank holds and who set each sound: the voice swap (.voice-applied.json, and banks an older voice swap
///    wrote whole), Characters or the Audio tab (.audio-choices.json "appliedFrom"), the mod's own files (a sound the
///    mod's bank changes that no record claims), or an earlier version (applied, origin not kept);
///  * the overlap decision: a change that alters sounds someone else set lists them (<see cref="SoundBankChange.Clashes"/>)
///    and takes one answer, Replace / Keep / Cancel (<see cref="AudioOverlap"/> words it);
///  * the single rebuild (<see cref="SoundBankChange.Commit"/>): each bank the change touches is built once through
///    <see cref="SoundBanks.Build"/> (the game's bank, the voice swap's takes, the audio editor's sounds), the records
///    first (so a write stopped part way still knows what may be in the banks), then the banks, then the records final.
/// One writer per mod at a time: a <see cref="SoundBankLease"/> holds the mod's lock from the scan to the end of the
/// rebuild, so the voice swap and an Audio Apply never rebuild the same bank at once or decide from stale records.
/// The window's places open their write session (ModWrites, review 3 card 1: installs wait) before the scan and keep
/// it until the rebuild is done; the static entry points (AudioWriter.Apply, VoiceSwap.Apply/Revert, the CLI, the
/// import screen) take the lease for the length of their call. Every rebuild writes inside a write session of its
/// own (<see cref="SoundBankChange.Commit"/>), committed when the banks are whole and failed when it throws, so no
/// bank is written outside one whoever calls (inside the window's session it nests).
/// Since the retest of 2026-11-25 (candidate 6 and the speed notes): a lease keeps the banks it read
/// (<see cref="BankReads"/>), so the game's copy of a bank is unpacked and parsed once for the scan, the rebuild and
/// the check (<see cref="SoundBankLease.CheckAudio"/>); an audio Apply builds only the banks holding a sound it
/// changes (every bank again after a write that stopped part way); and a voice rebuild that throws after a file of
/// the mod moved keeps its records, marked unfinished, instead of putting the old ones back over the new bank (AUD-N2).
public static class ModSoundBanks
{
    static readonly Dictionary<string, SemaphoreSlim> Locks = new(StringComparer.OrdinalIgnoreCase);
    static int _held;

    /// The longest a static entry point waits for another writer of the same mod's banks.
    public static TimeSpan Wait { get; set; } = TimeSpan.FromMinutes(10);

    /// Some mod's banks are being changed now (a lease is held).
    public static bool Busy => Volatile.Read(ref _held) > 0;

    /// Raised (on the thread that let go) when a lease ends.
    public static event Action? LeaseEnded;

    static string Key(string modRoot) => Path.GetFullPath(modRoot).TrimEnd('\\', '/');

    static SemaphoreSlim LockOf(string modRoot)
    {
        lock (Locks)
        {
            string k = Key(modRoot);
            if (!Locks.TryGetValue(k, out var s)) Locks[k] = s = new SemaphoreSlim(1, 1);
            return s;
        }
    }

    /// The mod's banks are being changed now (tests).
    internal static bool IsHeld(string modRoot) => LockOf(modRoot).CurrentCount == 0;

    /// Waits for the mod's banks (another writer of the same mod finishes first) and holds them until disposed.
    public static async Task<SoundBankLease> OpenAsync(string modRoot, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(modRoot)) throw new InvalidOperationException("Pick a working mod first: the sounds are written into it.");
        var gate = LockOf(modRoot);
        await gate.WaitAsync(ct).ConfigureAwait(false);
        Interlocked.Increment(ref _held);
        return new SoundBankLease(Key(modRoot), gate);
    }

    /// <see cref="OpenAsync"/> for a caller on a worker thread (the static entry points): waits at most <see cref="Wait"/>.
    public static SoundBankLease Open(string modRoot)
    {
        if (string.IsNullOrWhiteSpace(modRoot)) throw new InvalidOperationException("Pick a working mod first: the sounds are written into it.");
        var gate = LockOf(modRoot);
        if (!gate.Wait(Wait)) throw new TimeoutException($"Another write to the sounds of “{Path.GetFileName(Key(modRoot))}” is still running; try again when it has finished.");
        Interlocked.Increment(ref _held);
        return new SoundBankLease(Key(modRoot), gate);
    }

    internal static void Ended(SemaphoreSlim gate)
    {
        Interlocked.Decrement(ref _held);
        gate.Release();
        LeaseEnded?.Invoke();
    }
}

/// One writer's hold on a mod's banks (<see cref="ModSoundBanks"/>): the changes are scanned, decided and committed
/// through it. Thread-safe to dispose from any thread; dispose it once the rebuild (and its check) is done.
public sealed class SoundBankLease : IDisposable
{
    readonly SemaphoreSlim _gate;
    int _ended;

    internal SoundBankLease(string modRoot, SemaphoreSlim gate) { ModRoot = modRoot; _gate = gate; }

    public string ModRoot { get; }

    /// Raised once when the lease ends.
    public event Action? Ended;

    void Alive()
    {
        if (Volatile.Read(ref _ended) != 0) throw new ObjectDisposedException(nameof(SoundBankLease), "The sound banks were let go: open them again.");
    }

    /// A change made under this lease is about to write: refused once the lease has ended (AUD-N4).
    internal void ThrowIfEnded() => Alive();

    BankReads? _reads;
    readonly object _readsGate = new();

    /// The banks read while this lease is held (candidate 6): the scan, the rebuild and the check after it share
    /// them, so the game's copy of a bank is unpacked and parsed once per change, not three or four times.
    internal BankReads Reads(Studio studio)
    {
        Alive();
        lock (_readsGate) return _reads is { } r && ReferenceEquals(r.Studio, studio) ? r : _reads = new BankReads(studio);
    }

    /// The check after an audio editor Apply (<see cref="AudioWriter.Check(Studio, AudioEditorModel)"/>), with the
    /// banks still held: it reads through the change's banks, so the game's banks aren't unpacked again.
    public List<string> CheckAudio(Studio studio, AudioEditorModel model)
    {
        Alive();
        Same(model.ModRoot);
        return AudioWriter.Check(Reads(studio), model);
    }

    /// An audio editor Apply from <paramref name="origin"/>'s place (AudioOrigin.Characters or AudioTab): only that
    /// place's pending edits are written; the other place's stay pending (review AUD-C1). Null: every pending edit
    /// (the CLI and tests, which ask nothing). The model's records are read again first (another writer may have
    /// changed them), then the sounds it would alter that someone else set are found. Reads the mod: off the UI thread.
    public SoundBankChange Audio(Studio studio, AudioEditorModel model, string? origin, ISoundsInMod? inMod = null)
    {
        Alive();
        Same(model.ModRoot);
        model.ReloadApplied();
        inMod ??= new SoundsInMod(Reads(studio), ModRoot);
        var plan = AudioApplyPlan.For(model, origin);
        var clashes = origin == null ? [] : AudioOverlap.ForAudioApply(model, origin, inMod);
        return new SoundBankChange(this, studio, SoundBankChange.Kind.Audio, origin) { Model = model, Plan = plan, ClashList = clashes, InMod = inMod };
    }

    /// A voice swap from Characters writing <paramref name="plan"/>'s takes (the voice editor's choices in it). The sounds
    /// it would alter that the Audio tab set (or an earlier version, or the mod's own files) are found.
    /// <paramref name="catalog"/>: which banks a sound is in (a sound let go of by Replace may be in more than one).
    public SoundBankChange Voice(Studio studio, VoicePlan plan, string voiceName, AudioCatalog? catalog = null, ISoundsInMod? inMod = null)
    {
        Alive();
        if (!plan.Replaced.Any())
            throw new InvalidOperationException(plan.Target.StartsWith("Player_", StringComparison.Ordinal)
                ? $"{plan.Bank.Name} has no clips usable for Link's voice (only cutscene lines or nothing matching); nothing written."
                : $"No clip chosen for any of {plan.Target}'s cues; nothing written.");
        inMod ??= new SoundsInMod(Reads(studio), ModRoot);
        var set = AudioChoiceSet.Load(ModRoot);
        if (set.ReadProblem != null) set = new AudioChoiceSet();
        var clashes = AudioOverlap.ForVoiceApply(set, catalog, plan.BarsPath, plan.Replaced.Select(c => c.Cue), voiceName, inMod);
        return new SoundBankChange(this, studio, SoundBankChange.Kind.Voice, AudioOrigin.Characters) { Voice = plan, Catalog = catalog, ClashList = clashes, InMod = inMod };
    }

    /// The voice swap of <paramref name="target"/> taken out (its takes are the game's sounds again; the audio
    /// editor's sounds in the bank stay). Nothing to ask.
    public SoundBankChange VoiceOff(Studio studio, string target)
    {
        Alive();
        return new SoundBankChange(this, studio, SoundBankChange.Kind.VoiceOff, AudioOrigin.Characters) { Target = target };
    }

    /// Saves the audio editor's choices (Save choices): the records are read again first, so a save never puts back
    /// what another writer changed meanwhile.
    public void SaveChoices(AudioEditorModel model)
    {
        Alive();
        Same(model.ModRoot);
        model.ReloadApplied();
        model.Save();
    }

    void Same(string modRoot)
    {
        if (string.IsNullOrWhiteSpace(modRoot) || !string.Equals(Path.GetFullPath(modRoot).TrimEnd('\\', '/'), ModRoot, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException($"These sound banks are “{Path.GetFileName(ModRoot)}”'s, not “{Path.GetFileName(modRoot)}”'s.");
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _ended, 1) != 0) return;
        _reads = null;   // the banks it read go with it
        ModSoundBanks.Ended(_gate);
        Ended?.Invoke();
    }
}

/// What an audio editor Apply writes (review AUD-C1): only the sounds the applying place changed; every other sound
/// stays as the last Apply wrote it.
public sealed class AudioApplyPlan
{
    /// The place applying (null: every place's edits).
    public string? Origin { get; private init; }
    /// What the audio editor's layer plays after the Apply: each sound that isn't the game's own (or the one under it).
    public Dictionary<string, AudioPick> Layer { get; } = new(StringComparer.Ordinal);
    /// Sounds the last Apply changed that go back now (to the voice swap's take, else the game's sound).
    public SortedSet<string> Restore { get; } = new(StringComparer.Ordinal);
    /// The sounds this Apply changes (its place's pending edits, and edits of unknown place).
    public SortedSet<string> InScope { get; } = new(StringComparer.Ordinal);
    /// The other place's pending edits, left pending.
    public SortedSet<string> LeftPending { get; } = new(StringComparer.Ordinal);

    /// The sounds this Apply writes now: new picks and the ones put back.
    public int Changed => InScope.Count(c => Layer.ContainsKey(c));

    public static AudioApplyPlan For(AudioEditorModel m, string? origin)
    {
        var plan = new AudioApplyPlan { Origin = origin };
        var cat = m.Catalog;
        var cues = m.Choices.Sounds.Keys.Concat(m.Applied).Concat(m.Choices.Pending.Keys).Where(cat.ByCue.ContainsKey).Distinct(StringComparer.Ordinal).ToList();
        foreach (var c in cues)
        {
            var pick = m.PickOf(c);
            var applied = m.AppliedPickOf(c);
            bool differs = pick != applied;
            string? pending = m.PendingOriginOf(c);
            bool mine = differs && (origin == null || pending == null || pending == origin);
            if (mine) plan.InScope.Add(c);
            else if (differs) plan.LeftPending.Add(c);
            var now = mine ? pick : applied;
            if (!now.IsOriginal) plan.Layer[c] = now;
        }
        foreach (var c in m.Applied) if (cat.ByCue.ContainsKey(c) && !plan.Layer.ContainsKey(c)) plan.Restore.Add(c);
        return plan;
    }
}

/// One change to a mod's banks, scanned under a <see cref="SoundBankLease"/>: the sounds it would alter that
/// someone else set (<see cref="Clashes"/>), the answer (<see cref="Decide"/>), and the one rebuild (<see cref="Commit"/>).
public sealed class SoundBankChange
{
    internal enum Kind { Audio, Voice, VoiceOff }

    readonly SoundBankLease _lease;
    readonly Studio _studio;
    readonly Kind _kind;
    OverlapAnswer? _answer;
    bool _done;

    internal SoundBankChange(SoundBankLease lease, Studio studio, Kind kind, string? origin) { _lease = lease; _studio = studio; _kind = kind; From = origin; }

    internal AudioEditorModel? Model { get; init; }
    internal AudioApplyPlan? Plan { get; set; }
    internal VoicePlan? Voice { get; init; }
    internal AudioCatalog? Catalog { get; init; }
    internal string? Target { get; init; }
    internal List<AudioClash> ClashList { get; init; } = [];
    internal ISoundsInMod? InMod { get; init; }

    /// The place the change comes from (AudioOrigin.Characters for the voice swap; null: every place, asks nothing).
    public string? From { get; }
    /// The sounds the change would alter that another place (or the voice swap, the mod's own files, an earlier
    /// version) set in the mod: asked about once, before anything is written.
    public IReadOnlyList<AudioClash> Clashes => ClashList;
    /// The audio editor's pending edits of the other place, which this Apply leaves pending.
    public int LeftPending => Plan?.LeftPending.Count ?? 0;
    /// The answer given (null: none asked; the change writes as it is: Replace for the audio editor, and for the
    /// voice swap the audio editor's sounds stay on top as they always have).
    public OverlapAnswer? Answer => _answer;

    /// Replace: the change goes ahead over the other's sounds. Keep: the other's sounds stay and only the rest is
    /// written. Cancel: nothing is (<see cref="Commit"/> refuses).
    public void Decide(OverlapAnswer answer)
    {
        _answer = answer;
        if (answer == OverlapAnswer.Keep && _kind == Kind.Audio && Model != null)
        {
            AudioOverlap.Keep(Model, ClashList);
            Plan = AudioApplyPlan.For(Model, From);
        }
    }

    /// The one rebuild: every bank the change touches built once, with the records. Reads and writes the mod: off the
    /// UI thread, while the lease is held. Refuses (ObjectDisposedException, nothing written) when the lease was let
    /// go since the scan (the window closed, Windows shutting down: AUD-N4, it went on writing without the lock).
    public SoundBankResult Commit()
    {
        _lease.ThrowIfEnded();
        if (_answer == OverlapAnswer.Cancel) throw new InvalidOperationException("The change was cancelled: nothing is written.");
        if (_done) throw new InvalidOperationException("This change was written already.");
        // AUD-N6: letting go of a sound means rebuilding every bank it is in, and only the game's sound list says
        // which those are. Without it only the voice's bank would be built, and the sound would stay in another bank
        // with no record: refused before anything is written
        if (_kind == Kind.Voice && Catalog == null && Released().Count > 0)
            throw new InvalidOperationException("The game's sound list couldn't be read, so the sounds to replace can't be let go of in every bank that holds them. Nothing was written: try again, or keep them.");
        _done = true;
        // the rebuild's own write session (nested in the window's when there is one): installs wait for it
        using var session = ModWrites.Open(_studio, ModWrites.For(_studio, _lease.ModRoot), _kind == Kind.Audio ? "the sounds" : "the voice");
        try
        {
            _lease.ThrowIfEnded();   // let go while it waited for an install
            var reads = _lease.Reads(_studio);
            var res = _kind switch
            {
                Kind.Audio => SoundBankWrite.Audio(reads, Model!, Plan!),
                Kind.Voice => SoundBankWrite.Voice(reads, _lease.ModRoot, Voice!, VoiceKeeps(), Released(), Catalog),
                _ => new SoundBankResult { Voice = new VoiceSwapResult(), VoiceRemoved = SoundBankWrite.VoiceOff(reads, _lease.ModRoot, Target!) },
            };
            session.Commit();
            return res;
        }
        catch { session.Fail(); throw; }
    }

    /// Voice Keep: the mod's own sounds the voice would have replaced stay (the audio editor's stay on top anyway).
    HashSet<string> VoiceKeeps() =>
        _answer == OverlapAnswer.Keep ? ClashList.Where(c => c.Owner == AudioOrigin.Mod).Select(c => c.Cue).ToHashSet(StringComparer.Ordinal) : [];

    /// Voice Replace: the audio editor lets go of its sounds that clash, so the voice's takes play.
    List<string> Released() =>
        _answer == OverlapAnswer.Replace ? ClashList.Where(c => c.Owner != AudioOrigin.Mod && c.Owner != AudioOrigin.VoiceSwap).Select(c => c.Cue).ToList() : [];
}

/// What a <see cref="SoundBankChange"/> wrote.
public sealed class SoundBankResult
{
    /// An audio editor Apply: what it wrote, changed and put back.
    public AudioWriteResult? Audio { get; init; }
    /// A voice swap: what it wrote (or, taken out, nothing).
    public VoiceSwapResult? Voice { get; init; }
    /// The voice swap taken out: the files removed.
    public List<string> VoiceRemoved { get; init; } = [];
    /// The audio editor's sounds let go of (a voice swap answered Replace), and the files that went with them.
    public List<string> Released { get; } = [];
    public List<string> ReleaseRemoved { get; } = [];
    /// The other place's pending edits left pending (an audio Apply).
    public int LeftPending { get; init; }
}

/// The rebuilds themselves (called by <see cref="SoundBankChange.Commit"/> with the lease held; never lock here).
/// Each works through the change's <see cref="BankReads"/> (candidate 6): the game's copy of a bank is unpacked once
/// for the scan, the layers, the build and the check.
internal static class SoundBankWrite
{
    // ------------------------------------------------------------------ the audio editor

    internal static SoundBankResult Audio(BankReads reads, AudioEditorModel model, AudioApplyPlan plan)
    {
        var studio = reads.Studio;
        if (string.IsNullOrWhiteSpace(model.ModRoot)) throw new InvalidOperationException("Pick a working mod first: the sounds are written into it.");
        _ = studio.Vanilla ?? throw new InvalidOperationException("Set the game dump in Settings first.");
        // the voice swap's records are part of every bank built: one that can't be read stops the Apply here, before
        // the journal (built without it, a bank would lose the voice's takes with nothing saying so)
        _ = VoiceApplied.ForWrite(model.ModRoot);
        var cat = model.Catalog;
        var mod = SoundBanks.Target(model.ModRoot);
        var result = new AudioWriteResult();
        model.TakeInFiles();   // files carried over from another mod are copied into this one now
        // a picked file copied in has a new path: what the layer plays is read again
        if (plan.InScope.Any(c => model.PickOf(c).File != null)) plan = AudioApplyPlan.For(model, plan.Origin);

        var layer = plan.Layer.Select(kv => cat.ByCue[kv.Key]).ToList();
        var restore = plan.Restore.Select(c => cat.ByCue[c]).ToList();
        var owned = layer.Concat(restore).Select(e => e.Cue).ToHashSet(StringComparer.Ordinal);
        // a write that stopped part way (this editor's, or the voice swap's): every bank is built again from the picks,
        // as every Apply used to. Otherwise only the banks of the sounds this Apply changes are, and in them a sound
        // it doesn't change stays as the mod's bank has it (speed note 2026-11-25: one changed sound rebuilt every
        // bank and made every imported file into the game's format again)
        bool whole = model.Unfinished || VoiceApplied.Unfinished(model.ModRoot) != null;
        var touched = whole ? owned : Touched(model, plan, layer);
        var reps = new Dictionary<string, AudioWriter.Replacement>(StringComparer.Ordinal);
        foreach (var e in layer.Where(e => touched.Contains(e.Cue))) reps[e.Cue] = AudioWriter.Materialize(studio, cat, e, plan.Layer[e.Cue], model.ModRoot, reads);

        // the records first: stopped part way, the next Apply knows every sound that may be in the banks (AUD-B2)
        model.SaveJournal(plan);
        try { return AudioBanks(reads, model, plan, mod, result, layer, reps, restore, owned, touched, whole); }
        catch
        {
            // the banks may be part written: the model shows the records as the journal left them ("unfinished"),
            // so Apply again rebuilds every bank of the audio editor's sounds
            try { model.ReloadApplied(); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
            throw;
        }
    }

    /// The sounds an Apply has to write again: the ones it changes or puts back, and an applied sound whose bank
    /// isn't in the mod any more or whose imported file was saved again after the bank was written.
    static HashSet<string> Touched(AudioEditorModel model, AudioApplyPlan plan, List<AudioEntry> layer)
    {
        var touched = plan.InScope.Concat(plan.Restore).ToHashSet(StringComparer.Ordinal);
        foreach (var e in layer)
        {
            if (touched.Contains(e.Cue)) continue;
            DateTime? file = null;
            if (plan.Layer[e.Cue].File is { } rel)
            {
                string f = Path.IsPathRooted(rel) ? rel : Path.Combine(model.ModRoot, rel.Replace('/', Path.DirectorySeparatorChar));
                if (File.Exists(f)) file = File.GetLastWriteTimeUtc(f);
            }
            foreach (var bankPath in e.Banks)
            {
                if (ModdedRomfs.Override(model.ModRoot, bankPath) is not { } b || (file is { } t && t > File.GetLastWriteTimeUtc(b))) { touched.Add(e.Cue); break; }
            }
        }
        return touched;
    }

    static SoundBankResult AudioBanks(BankReads reads, AudioEditorModel model, AudioApplyPlan plan, ModTarget mod, AudioWriteResult result,
                                      List<AudioEntry> layer, Dictionary<string, AudioWriter.Replacement> reps, List<AudioEntry> restore, HashSet<string> owned,
                                      HashSet<string> touched, bool whole)
    {
        var studio = reads.Studio;
        var cat = model.Catalog;
        var banks = layer.Concat(restore).Where(e => touched.Contains(e.Cue)).SelectMany(e => e.Banks).Distinct(StringComparer.Ordinal).OrderBy(b => b, StringComparer.Ordinal).ToList();
        var written = new List<string>();
        var removed = new List<string>();
        foreach (var bankPath in banks)
        {
            var game = reads.Game(bankPath).ByName;
            var have = whole ? null : reads.Mod(model.ModRoot, bankPath).ByName;   // read once: the build below starts from it
            var audio = new Dictionary<string, BankTake>(StringComparer.Ordinal);
            foreach (var e in layer)
            {
                if (!game.TryGetValue(e.Cue, out var slot)) continue;
                // a sound this Apply doesn't change: as the mod's bank holds it (and its stream file), not made again
                if (!touched.Contains(e.Cue) && have != null && have.TryGetValue(e.Cue, out var mine) && SoundBanks.TakeInMod(model.ModRoot, mine) is { } kept
                    && ((mine.TypeField & 1) == 0 || kept.Stream != null))
                {
                    audio[e.Cue] = kept;
                    continue;
                }
                if (!reps.TryGetValue(e.Cue, out var r)) reps[e.Cue] = r = AudioWriter.Materialize(studio, cat, e, plan.Layer[e.Cue], model.ModRoot, reads);
                audio[e.Cue] = new BankTake(AudioWriter.SlotAmta(slot.Amta, r), r.BankBwav, r.Stream);
            }
            var voice = VoiceSwap.LayerInMod(reads, model.ModRoot, bankPath);
            var built = SoundBanks.Build(reads, mod, bankPath, voice, audio, owned);
            result.BankSizes[bankPath] = built.Size;
            if (built.InMod && built.AudioCues.Count > 0) written.Add(bankPath);
            written.AddRange(built.AudioStreams);
            removed.AddRange(built.Removed);
            VoiceSwap.Claim(model.ModRoot, bankPath, built.VoiceStreams);   // a voice take put back that streams: the voice's file
        }
        written = written.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        result.Written.AddRange(written);
        // the record lists every file of the audio editor's sounds: the ones of banks not built this time stay on it
        var record = new List<string>(written);
        var rebuilt = banks.ToHashSet(StringComparer.Ordinal);
        var before = (Import.BuildRecords.Load(Import.BuildRecords.PathFor(mod.Romfs)).GetValueOrDefault(AudioWriter.RecordKey)?.Files ?? []).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var e in layer)
        {
            foreach (var b in e.Banks) if (!rebuilt.Contains(b) && before.Contains(b)) record.Add(b);
            if (!e.Banks.Any(rebuilt.Contains) && before.Contains(SoundBanks.StreamPath(e.Cue))) record.Add(SoundBanks.StreamPath(e.Cue));
        }
        record = record.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        result.Removed.AddRange(removed.Distinct(StringComparer.OrdinalIgnoreCase));
        try { result.Removed.AddRange(Import.BuildRecords.Replace(mod.Romfs, AudioWriter.RecordKey, record, null).Except(result.Removed, StringComparer.OrdinalIgnoreCase)); }
        catch { reads.FileChanged(); throw; }
        result.Changed = plan.Changed;
        result.Restored = plan.Restore.Count;
        model.MarkApplied(plan);
        model.Save();
        return new SoundBankResult { Audio = result, LeftPending = plan.LeftPending.Count };
    }

    // ------------------------------------------------------------------ the voice swap

    /// Writes the voice swap's takes into <paramref name="plan"/>'s bank, minus <paramref name="keep"/> (the mod's own
    /// sounds kept), and lets the audio editor go of <paramref name="release"/> (Replace) in the same rebuild.
    internal static SoundBankResult Voice(BankReads reads, string modRoot, VoicePlan plan, IReadOnlySet<string> keep, IReadOnlyCollection<string> release, AudioCatalog? cat)
    {
        var studio = reads.Studio;
        _ = studio.Vanilla ?? throw new InvalidOperationException("Set the game dump in Settings first.");
        var mod = SoundBanks.Target(modRoot);
        var result = new VoiceSwapResult();
        var game = SoundBanks.ByName(plan.LinkBars);
        var takes = plan.Replaced.Where(c => !keep.Contains(c.Cue)).ToList();
        var voice = new Dictionary<string, BankTake>(StringComparer.Ordinal);
        foreach (var ch in takes)
            if (game.TryGetValue(ch.Cue, out var target))
                voice[ch.Cue] = VoiceSwap.Take(studio, target, plan.SourceEntry(studio, ch.Source!), ch.Source!.BankPath ?? plan.Bank.BankPath);

        // what the records hold now, read before anything is written: a file that is there but can't be read stops
        // the swap (candidate 2: it was read as "no voice swap" and saved over)
        var voiceBefore = VoiceApplied.ForWrite(modRoot).GetValueOrDefault(plan.Target);
        var released = release.Distinct(StringComparer.Ordinal).ToList();
        AudioChoiceSet? audioBefore = null, audioAfter = null;
        if (released.Count > 0)
        {
            audioBefore = AudioChoiceSet.Load(modRoot);
            if (audioBefore.ReadProblem != null) throw new InvalidOperationException(audioBefore.ReadProblem);
            audioAfter = audioBefore.Clone();
            foreach (var c in released)
            {
                audioAfter.Applied.Remove(c);
                audioAfter.AppliedFrom.Remove(c);
                audioAfter.Pending.Remove(c);
                if (audioAfter.Sounds.TryGetValue(c, out var chs)) { if (chs.Locked) audioAfter.Sounds[c] = new AudioChoice(AudioPick.Original, true); else audioAfter.Sounds.Remove(c); }
            }
        }
        // owned: the plan's cues and the takes the last voice swap of this target wrote (read before it is replaced),
        // less the mod's own sounds kept
        var owned = plan.Cues.Select(c => c.Cue).Concat(voiceBefore?.Takes.Keys ?? []).Where(c => !keep.Contains(c)).ToHashSet(StringComparer.Ordinal);

        // the records first, with the "unfinished" mark (AUD-N2): the takes being written, and the last swap's takes
        // this one drops (they are in the bank until it is built), so the records name every sound that may be the
        // voice's whatever happens next. The audio editor's records keep the sounds it lets go of, marked unfinished,
        // until the banks are built.
        var now = takes.ToDictionary(c => c.Cue, c => $"{c.Source!.BankPath ?? plan.Bank.BankPath}|{c.Source.Name}", StringComparer.Ordinal);
        var journal = new Dictionary<string, string>(now, StringComparer.Ordinal);
        if (voiceBefore != null && string.Equals(voiceBefore.Bank, plan.BarsPath, StringComparison.Ordinal))
            foreach (var (cue, from) in voiceBefore.Takes) journal.TryAdd(cue, from);
        string records = VoiceApplied.PathFor(modRoot);
        string? markBefore = LibraryFile.Unfinished(records);
        int start = reads.FilesChanged;
        LibraryFile.MarkUnfinished(records, VoiceMark(plan.Target));
        try
        {
            VoiceApplied.Save(modRoot, plan.Target, plan.BarsPath, journal);
            if (audioBefore != null) { var j = audioBefore.Clone(); j.Unfinished = true; j.Save(modRoot); }
            var res = VoiceBanks(reads, modRoot, plan, released, audioAfter, cat, mod, result, voice, owned);
            // the banks are whole: the records as they are now
            if (journal.Count != now.Count) VoiceApplied.Save(modRoot, plan.Target, plan.BarsPath, now);
            audioAfter?.Save(modRoot);
            EndMark(records, markBefore, plan.Target, finished: true);
            return res;
        }
        catch
        {
            // nothing in the mod moved: the records go back as they were. Otherwise they stay as written above, with
            // the mark: the bank may already play the new takes, and putting the old records back over it made the
            // next scan call them "the mod's own sound" (AUD-N2). The next voice swap or Apply finishes it.
            if (reads.FilesChanged == start)
            {
                try
                {
                    VoiceApplied.Save(modRoot, plan.Target, voiceBefore?.Bank, voiceBefore?.Takes);
                    audioBefore?.Save(modRoot);
                    EndMark(records, markBefore, plan.Target, finished: false);
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
            }
            throw;
        }
    }

    static SoundBankResult VoiceBanks(BankReads reads, string modRoot, VoicePlan plan, List<string> released, AudioChoiceSet? audioAfter, AudioCatalog? cat, ModTarget mod,
                                      VoiceSwapResult result, Dictionary<string, BankTake> voice, HashSet<string> owned)
    {
        var studio = reads.Studio;
        string modRomfs = mod.Romfs;
        var res = new SoundBankResult { Voice = result };
        // the audio editor's sounds that stay on top: its applied list without the ones let go of
        IReadOnlyCollection<string> applied = audioAfter?.Applied ?? AudioChoiceSet.Load(modRoot).Applied;
        HashSet<string>? audioKeep = null;
        if (released.Count > 0)
        {
            res.Released.AddRange(released);
            audioKeep = (Import.BuildRecords.Load(Import.BuildRecords.PathFor(modRomfs)).GetValueOrDefault(AudioWriter.RecordKey)?.Files ?? []).ToHashSet(StringComparer.OrdinalIgnoreCase);
            foreach (var c in released) audioKeep.Remove(SoundBanks.StreamPath(c));
        }

        // the one rebuild: the voice's bank, and any other bank a released sound is in
        var banks = new List<string> { plan.BarsPath };
        banks.AddRange(released.SelectMany(c => cat?.ByCue.GetValueOrDefault(c)?.Banks ?? []).Where(b => b != plan.BarsPath).Distinct(StringComparer.Ordinal).Where(b => studio.Vanilla!.Exists(b)));
        foreach (var bankPath in banks)
        {
            bool mine = bankPath == plan.BarsPath;
            var audio = SoundBanks.AudioLayerInMod(reads, modRoot, bankPath, applied);
            var v = mine ? voice : VoiceSwap.LayerInMod(reads, modRoot, bankPath);
            var bankOwned = mine ? owned.Concat(released).ToHashSet(StringComparer.Ordinal) : released.ToHashSet(StringComparer.Ordinal);
            var built = SoundBanks.Build(reads, mod, bankPath, v, audio, bankOwned);
            if (mine)
            {
                result.Replaced = built.VoiceCues.Count;
                result.BarsSize = built.Size;
                if (built.InMod && built.VoiceCues.Count > 0) result.Written.Add(plan.BarsPath);
                result.Written.AddRange(built.VoiceStreams);
                result.Removed.AddRange(built.Removed);
            }
            else
            {
                res.ReleaseRemoved.AddRange(built.Removed);
                VoiceSwap.Claim(modRoot, bankPath, built.VoiceStreams);
            }
            if (audioKeep != null && (!built.InMod || built.AudioCues.Count == 0)) audioKeep.Remove(bankPath);
        }
        try
        {
            result.Removed.AddRange(VoiceSwap.Record(modRomfs, "voice:" + plan.Target, result.Written).Except(result.Removed, StringComparer.OrdinalIgnoreCase));
            if (audioKeep != null)
                res.ReleaseRemoved.AddRange(Import.BuildRecords.Replace(modRomfs, AudioWriter.RecordKey, audioKeep.ToList(), null).Except(res.ReleaseRemoved, StringComparer.OrdinalIgnoreCase).Except(result.Removed, StringComparer.OrdinalIgnoreCase));
        }
        catch { reads.FileChanged(); throw; }   // the file record removes leftovers: it may have taken some
        return res;
    }

    /// What the "unfinished" mark beside .voice-applied.json says while <paramref name="target"/>'s bank is rebuilt.
    static string VoiceMark(string target) => $"the voice of {target}";

    /// A voice rebuild of <paramref name="target"/> ended: finished, or stopped before any file of the mod moved.
    /// The mark goes, unless one was there before for another target (its stopped rebuild is still unfinished) or,
    /// when this one only stopped early, for this target too: then the earlier mark is put back.
    static void EndMark(string records, string? before, string target, bool finished)
    {
        if (before == null || (finished && before == VoiceMark(target))) LibraryFile.ClearUnfinished(records);
        else LibraryFile.MarkUnfinished(records, before);
    }

    /// Takes the voice swap of <paramref name="target"/> out (see VoiceSwap.Revert). Returns the romfs paths removed.
    internal static List<string> VoiceOff(BankReads reads, string modRoot, string target)
    {
        var studio = reads.Studio;
        string tb = VoiceSwap.TargetBank(target) ?? target, key = "voice:" + tb;
        string modRomfs = Path.Combine(modRoot, "romfs");
        var stored = VoiceApplied.ForWrite(modRoot).GetValueOrDefault(tb);
        var recorded = Import.BuildRecords.Load(Import.BuildRecords.PathFor(modRomfs)).GetValueOrDefault(key)?.Files ?? [];
        string? bankPath = stored?.Bank ?? recorded.FirstOrDefault(f => f.EndsWith(".bars.zs", StringComparison.OrdinalIgnoreCase));
        var removed = new List<string>();
        string records = VoiceApplied.PathFor(modRoot);
        string? markBefore = LibraryFile.Unfinished(records);
        int start = reads.FilesChanged;
        LibraryFile.MarkUnfinished(records, VoiceMark(tb));
        try
        {
            // the records first: rebuilt from them, the bank has no voice
            VoiceApplied.Save(modRoot, tb, null, null);
            if (bankPath != null && studio?.Vanilla?.Exists(bankPath) == true)
            {
                // the takes kept for the target; for a voice swap made before they were kept: every cue of the bank
                IEnumerable<string> owned = stored != null ? stored.Takes.Keys : reads.Game(bankPath).Bars.Entries.Select(e => e.Name);
                var audio = SoundBanks.AudioLayerInMod(reads, modRoot, bankPath, AudioChoiceSet.Load(modRoot).Applied);
                var voice = VoiceSwap.LayerInMod(reads, modRoot, bankPath);   // another target's takes in the same bank, if any
                removed.AddRange(SoundBanks.Build(reads, SoundBanks.Target(modRoot), bankPath, voice, audio, owned).Removed);
            }
            try { removed.AddRange(VoiceSwap.Record(modRomfs, key, []).Except(removed, StringComparer.OrdinalIgnoreCase)); }
            catch { reads.FileChanged(); throw; }
            EndMark(records, markBefore, tb, finished: true);
            return removed;
        }
        catch
        {
            // the takes go back on the record either way: they name every sound that may still be the voice's in the
            // bank. When files of the mod moved, the mark stays too (AUD-N2): taking the voice out again finishes it.
            try
            {
                if (stored != null) VoiceApplied.Save(modRoot, tb, stored.Bank, stored.Takes);
                if (reads.FilesChanged == start) EndMark(records, markBefore, tb, finished: false);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
            throw;
        }
    }
}

/// What the mod plays now, as the sound-bank module reads it to decide who set a sound: the voice swap's takes, the
/// banks an older voice swap wrote without keeping its takes, and whether the mod's copy of a cue differs from the
/// game's. Tests make their own without the game.
public interface ISoundsInMod
{
    /// cue -> "bank|clip" (.voice-applied.json).
    IReadOnlyDictionary<string, string> VoiceTakes { get; }
    /// The voice swap set this cue of the bank: one of its takes, or a bank an older voice swap wrote whole.
    bool VoiceOwns(string bankPath, string cue);
    /// The mod's copy of the bank plays something other than the game's sound for the cue (false: no copy, or the
    /// game's sound).
    bool DiffersFromGame(string bankPath, string cue);
}

/// <see cref="ISoundsInMod"/> read from a mod: each bank is read and parsed once (review AUD-P2: once per cue).
/// Made by a <see cref="SoundBankLease"/> it reads through the change's banks (<see cref="BankReads"/>), so the
/// bank the scan parsed is the one the rebuild starts from (candidate 6).
public sealed class SoundsInMod : ISoundsInMod
{
    readonly BankReads _reads;
    readonly string _modRoot;
    readonly Dictionary<string, Dictionary<string, BarsEntry>?> _mod = new(StringComparer.Ordinal);
    readonly Dictionary<string, Dictionary<string, BarsEntry>> _game = new(StringComparer.Ordinal);
    readonly HashSet<string> _oldVoiceBanks;

    public SoundsInMod(Studio studio, string modRoot) : this(new BankReads(studio), modRoot) { }

    internal SoundsInMod(BankReads reads, string modRoot)
    {
        _reads = reads;
        _modRoot = modRoot;
        var applied = VoiceApplied.Load(modRoot);
        VoiceTakes = applied.Values.SelectMany(s => s.Takes).GroupBy(kv => kv.Key, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.First().Value, StringComparer.Ordinal);
        // a voice swap from before its takes were kept: the bank it recorded is the voice's, every cue of it
        _oldVoiceBanks = Import.BuildRecords.Load(Import.BuildRecords.PathFor(Path.Combine(modRoot, "romfs")))
            .Where(kv => kv.Key.StartsWith("voice:", StringComparison.Ordinal) && !applied.ContainsKey(kv.Key["voice:".Length..]))
            .SelectMany(kv => kv.Value.Files).Where(f => f.EndsWith(".bars.zs", StringComparison.OrdinalIgnoreCase)).ToHashSet(StringComparer.OrdinalIgnoreCase);
    }

    public IReadOnlyDictionary<string, string> VoiceTakes { get; }

    /// Banks of the mod read so far (tests: once each per scan).
    public int ModBanksRead { get; private set; }

    public bool VoiceOwns(string bankPath, string cue) => VoiceTakes.ContainsKey(cue) || _oldVoiceBanks.Contains(bankPath);

    public bool DiffersFromGame(string bankPath, string cue)
    {
        var mine = ModBank(bankPath);
        if (mine == null) return false;
        var game = GameBank(bankPath);
        if (game == null || !game.TryGetValue(cue, out var g)) return false;
        if (!mine.TryGetValue(cue, out var m)) return true;
        return m.Bwav == null || g.Bwav == null || !AudioBars.SameAudio(m.Bwav, g.Bwav);
    }

    Dictionary<string, BarsEntry>? ModBank(string bankPath)
    {
        lock (_mod)
        {
            if (_mod.TryGetValue(bankPath, out var hit)) return hit;
            Dictionary<string, BarsEntry>? res = null;
            var bank = _reads.Mod(_modRoot, bankPath);
            if (bank.File != null)
            {
                ModBanksRead++;
                res = bank.ByName ?? new(StringComparer.Ordinal);   // unreadable: the mod's own
            }
            return _mod[bankPath] = res;
        }
    }

    Dictionary<string, BarsEntry>? GameBank(string bankPath)
    {
        lock (_game)
        {
            if (_game.TryGetValue(bankPath, out var hit)) return hit;
            Dictionary<string, BarsEntry>? res;
            try { res = _reads.Game(bankPath).ByName; }
            catch (Exception e) when (e is FileNotFoundException or InvalidDataException or ArgumentException or IndexOutOfRangeException) { res = null; }
            if (res != null) _game[bankPath] = res;
            return res;
        }
    }
}

/// <see cref="ISoundsInMod"/> from given facts (tests, and the older forms of AudioOverlap's scans).
public sealed class FixedSoundsInMod(IReadOnlyDictionary<string, string>? voiceTakes = null, Func<string, bool>? differs = null, IEnumerable<string>? oldVoiceBanks = null) : ISoundsInMod
{
    readonly HashSet<string> _old = new(oldVoiceBanks ?? [], StringComparer.OrdinalIgnoreCase);
    public IReadOnlyDictionary<string, string> VoiceTakes { get; } = voiceTakes ?? new Dictionary<string, string>();
    public bool VoiceOwns(string bankPath, string cue) => VoiceTakes.ContainsKey(cue) || _old.Contains(bankPath);
    public bool DiffersFromGame(string bankPath, string cue) => differs?.Invoke(cue) ?? false;
}
