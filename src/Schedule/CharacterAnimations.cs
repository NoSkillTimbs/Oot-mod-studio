using OotModStudio.Import.Anim;
using OotModStudio.Mods;

namespace OotModStudio.Schedule;

/// A clip a mod added to one of a character's animation sets, with the sequences that play it (empty = none does;
/// meaningful only when the character's sequences are known) and the spare sequence it was bound to, if any.
public sealed record ImportedClip(string Name, IReadOnlyList<string> Players, bool SequencesKnown, string Mod = "", string ModRoot = "", string Archive = "", SlotBinding? Bound = null)
{
    public string Suffix => !SequencesKnown ? "" : Bound != null ? "plays as " + Bound.Sequence : Players.Count == 0 ? "no sequence plays this" : "played by " + string.Join(", ", Players.Take(3)) + (Players.Count > 3 ? ", …" : "");
    public override string ToString() => Name;
}

/// An imported clip bound to a spare sequence, and the mod that holds the binding.
public sealed record BoundSlot(SlotBinding Binding, string Mod, string ModRoot);

/// What a step that names a sequence plays for a character: the one rule behind the Node tab, the text view and
/// the CLI.
///   <paramref name="Clips"/>: the clips of the sequence's own path that the character has (a sequence file is
///   shared and names many it doesn't), in play order; for a character without a sequence file, the guess.
///   <paramref name="Choice"/>: they are alternatives under different conditions, not an order.
///   <paramref name="After"/>: clips the character has behind the sequence's "next" links.
///   <paramref name="Missing"/>: clips the sequence names that are in none of the character's sets.
///   <paramref name="Imported"/>: the imported clip the sequence was given, when it is a bound spare sequence.
public sealed record Played(bool SequencesKnown, bool IsSequence, IReadOnlyList<string> Clips, bool Choice, IReadOnlyList<string> After, IReadOnlyList<string> Missing, string? Imported)
{
    public static readonly Played Unknown = new(false, false, [], false, [], [], null);
}

/// The names a step of a character can be given. <paramref name="Sequences"/>: its sequences (from its sequence
/// file) and the names its schedules already use. <paramref name="Guessed"/>: for a character without a sequence
/// file only, its clip names: a guess that a sequence by that name exists. <paramref name="Note"/> says so.
public sealed record StepNames(IReadOnlyList<string> Sequences, IReadOnlyList<string> Guessed, string? Note)
{
    public const string GuessedNote = "guessed from clip names: this character has no sequence file";
    public static readonly StepNames None = new([], [], null);
    public IEnumerable<string> All => Sequences.Concat(Guessed);
}

/// Everything known about a character's animations under one mod, as of the files' stamps: an immutable answer.
public sealed class CharacterAnimationFacts
{
    public string Character { get; }
    /// The mod the files were read through; null = the game's own.
    public string? ModRoot { get; }
    readonly ScheduleAnimations _tables;
    /// The stamp of everything read: the files, the mods looked in for imports, their binding files.
    internal IReadOnlyList<string> Stamps { get; }

    internal CharacterAnimationFacts(string character, string? modRoot, ScheduleAnimations tables, IReadOnlyList<ImportedClip> imported, IReadOnlyList<BoundSlot> bindings, IReadOnlyList<string> stamps)
    {
        Character = character; ModRoot = modRoot; _tables = tables; Imported = imported; Bindings = bindings; Stamps = stamps;
    }

    /// The sequence and clip tables themselves (for tools that list them).
    public ScheduleAnimations Tables => _tables;
    /// The character's animation sets (romfs paths).
    public IReadOnlyList<string> Sets => _tables.Archives;
    public string? ModelPath => _tables.ModelPath;
    /// False: the character has no readable sequence file, and names are matched to clips by guessing.
    public bool HasSequences => _tables.HasSequences;
    public string Source => _tables.Source;
    public IReadOnlyList<string> Sequences => _tables.SequenceNames;
    public bool IsSequence(string name) => _tables.IsSequence(name);
    /// The clips a sequence names, with their roles.
    public IReadOnlyList<AsbSequenceClip> ClipsOf(string sequence) => _tables.SequenceClips(sequence);
    public bool HasClip(string clip) => _tables.Clip(clip) != null;
    /// Seconds a sequence needs to be seen once; null when not known.
    public double? Seconds(string sequence) { try { return _tables.Seconds(sequence); } catch { return null; } }

    /// Clips mods added to the character's sets (the copies made for spare sequences are not listed).
    public IReadOnlyList<ImportedClip> Imported { get; }
    /// Imported clips bound to a spare sequence of the character, in any of the mods looked in.
    public IReadOnlyList<BoundSlot> Bindings { get; }

    /// The imported clip a spare sequence was given; null when the sequence isn't a bound slot.
    public string? BoundClip(string sequence)
    {
        foreach (var b in Bindings) if (b.Binding.Sequence == sequence) return b.Binding.Clip;
        return null;
    }

    /// What a step naming <paramref name="sequence"/> plays for this character.
    public Played Plays(string sequence)
    {
        string? imported = BoundClip(sequence);
        if (sequence.Length == 0 || sequence == "(default)") return Played.Unknown with { SequencesKnown = HasSequences, Imported = imported };
        if (!HasSequences)
            return new Played(false, false, _tables.GuessClipsFor(sequence), false, [], [], imported);
        if (!IsSequence(sequence)) return new Played(true, false, [], false, [], [], imported);
        var clips = ClipsOf(sequence).Where(c => !c.FromParameter).ToList();
        var main = clips.Where(c => c.Role == AsbClipRole.Main && HasClip(c.Clip)).ToList();
        // clips under different conditions are alternatives (by emotion, by what is held …), not an order
        bool choice = main.Select(c => c.When).Distinct().Count() > 1;
        return new Played(true, true, main.Select(c => c.Clip).ToList(), choice,
            clips.Where(c => c.Role == AsbClipRole.After && HasClip(c.Clip)).Select(c => c.Clip).ToList(),
            clips.Where(c => !HasClip(c.Clip)).Select(c => c.Clip).ToList(), imported);
    }

    /// <see cref="Plays"/> in words: "plays A → B → C; then D", "" when nothing is known to say.
    public string PlaysText(string sequence)
    {
        var p = Plays(sequence);
        if (p.Imported != null) return $"plays the imported clip {p.Imported} through the spare sequence {sequence}";
        if (!p.SequencesKnown) return p.Clips.Count > 0 ? $"probably plays {string.Join(" → ", p.Clips.Take(4))} ({StepNames.GuessedNote})" : "";
        if (!p.IsSequence) return sequence.Length == 0 || sequence == "(default)" ? "" : $"not one of {Character}'s sequences";
        if (p.Clips.Count == 0 && p.After.Count == 0 && p.Missing.Count > 0)
            return $"its clips ({string.Join(", ", p.Missing.Take(2))}{(p.Missing.Count > 2 ? ", …" : "")}) aren't in {Character}'s animation sets";
        string text = p.Clips.Count == 0 ? "" : p.Choice
            ? "plays one of " + string.Join(", ", p.Clips.Take(3)) + (p.Clips.Count > 3 ? $" (+{p.Clips.Count - 3}, by the character's state)" : " (by the character's state)")
            : "plays " + string.Join(" → ", p.Clips.Take(4)) + (p.Clips.Count > 4 ? $" (+{p.Clips.Count - 4})" : "");
        if (p.After.Count > 0) text += (text.Length > 0 ? "; then " : "then ") + string.Join(", ", p.After.Take(2)) + (p.After.Count > 2 ? ", …" : "");
        return text;
    }

    static IEnumerable<string> Used(IEnumerable<CharacterSchedule> schedules, string character, bool moving) =>
        schedules.Where(x => x.Character == character).SelectMany(x => x.Tables).SelectMany(t => t.Entries)
            .SelectMany(e => moving ? new[] { e.ArrivalAS, e.WaitArrivalAS, e.MovingAS } : [e.ArrivalAS, e.WaitArrivalAS]).OfType<string>().Where(n => n.Length > 0);

    /// Whether a step of the character may name this: one of its sequences when they are known. Without a sequence
    /// file there is only evidence: its schedules already use the name, clips match it, or it is an imported clip;
    /// and a character whose sets can't be read gets no false alarm (true).
    public bool Knows(string name, IEnumerable<CharacterSchedule> schedules)
    {
        if (HasSequences) return IsSequence(name);
        if (Sets.Count == 0) return true;
        if (_tables.GuessClipsFor(name).Count > 0) return true;
        if (Imported.Any(c => c.Name == name)) return true;
        return Used(schedules, Character, moving: true).Contains(name);
    }

    /// The names to offer for a step (the face-only sequences, Face_…, are left out but can be typed).
    public StepNames NamesForSteps(IEnumerable<CharacterSchedule> schedules)
    {
        var names = new SortedSet<string>(Used(schedules, Character, moving: false), StringComparer.Ordinal);
        if (HasSequences)
        {
            foreach (var q in Sequences) if (!q.StartsWith("Face_", StringComparison.Ordinal)) names.Add(q);
            return new StepNames(names.ToList(), [], null);
        }
        var guessed = _tables.ClipNames.Where(c => !names.Contains(c)).OrderBy(c => c, StringComparer.Ordinal).ToList();
        return new StepNames(names.ToList(), guessed, guessed.Count > 0 ? StepNames.GuessedNote : null);
    }

}

/// What the app knows about a character's animations: its sequences, the clips each plays, the clips it has, the
/// clips mods imported (and which sequences play them), spare sequence slots and their bindings, clip lengths.
/// One place answers "can this step play X?", for one character under one mod.
///
/// Asking never blocks: <see cref="Known"/> returns the last answer read (null before the first) and starts a read
/// in the background when the answer may be out of date; <see cref="Changed"/> says when a newer one is there.
/// An answer is kept for as long as the stamp (<see cref="ModdedRomfs.Stamp"/>) of every file it was read from
/// stays the same, so choosing another Workshop mod, importing, clearing or binding makes the next answer a new one.
/// Writes made through <see cref="ModWrites"/> are noticed by themselves; call <see cref="Invalidate"/> after
/// anything else that may have changed files.
public sealed class CharacterAnimations : IDisposable
{
    readonly Studio _studio;
    readonly Func<IReadOnlyList<ModTarget>> _importMods;
    readonly SynchronizationContext? _context;
    readonly object _lock = new();
    readonly Dictionary<(string Character, string Mod), Entry> _entries = [];
    bool _disposed;

    sealed class Entry
    {
        public CharacterAnimationFacts? Facts;
        public bool Settled;
        public int Version;
        public Task<CharacterAnimationFacts?>? Loading;
    }

    /// Raised with the character when a newer answer for it is there: on <paramref name="context"/> when one was
    /// given (the UI thread), else on the thread that read it.
    public event Action<string>? Changed;

    /// <paramref name="importMods"/>: the mods to look in for imported clips (default: the library's and the
    /// Workshop mod). It is called on a background thread.
    public CharacterAnimations(Studio studio, Func<IReadOnlyList<ModTarget>>? importMods = null, SynchronizationContext? context = null)
    {
        _studio = studio;
        _importMods = importMods ?? (() => ModWrites.Targets(studio));
        _context = context;
        ModWrites.Changed += OnModWrite;
    }

    public void Dispose()
    {
        _disposed = true;
        ModWrites.Changed -= OnModWrite;
    }

    void OnModWrite(ModWrite w) => Invalidate();

    static string Norm(string? modRoot) => string.IsNullOrWhiteSpace(modRoot) ? "" : Path.GetFullPath(modRoot);

    Entry EntryFor(string character, string? modRoot)
    {
        var key = (character, Norm(modRoot));
        if (!_entries.TryGetValue(key, out var e)) _entries[key] = e = new Entry();
        return e;
    }

    /// The last answer read for the character under the mod; null when none was read yet. Never blocks: when the
    /// answer may be out of date a read is started, and <see cref="Changed"/> follows if it finds something new.
    public CharacterAnimationFacts? Known(string character, string? modRoot)
    {
        lock (_lock)
        {
            var e = EntryFor(character, modRoot);
            if (!e.Settled && e.Loading == null) Start(e, character, modRoot);
            return e.Facts;
        }
    }

    /// True when <see cref="Known"/> is the answer for the files as they are now (as far as the app has been told).
    /// While false, "the character has no such animation" is not yet a fact.
    public bool Settled(string character, string? modRoot)
    {
        lock (_lock) return EntryFor(character, modRoot).Settled;
    }

    /// The settled answer, waited for; null when the character's files can't be read at all (no game dump).
    public Task<CharacterAnimationFacts?> Get(string character, string? modRoot)
    {
        lock (_lock)
        {
            var e = EntryFor(character, modRoot);
            if (e.Settled) return Task.FromResult(e.Facts);
            if (e.Loading == null) Start(e, character, modRoot);
            return e.Loading!;
        }
    }

    /// Files may have changed (an import window closed, the tab was shown again): every answer, or one
    /// character's, is checked against the files before it counts as settled again.
    public void Invalidate(string? character = null)
    {
        lock (_lock)
            foreach (var (key, e) in _entries)
                if (character == null || key.Character == character) { e.Settled = false; e.Version++; }
    }

    void Start(Entry e, string character, string? modRoot) => e.Loading = Task.Run(() => Load(e, character, modRoot));

    CharacterAnimationFacts? Load(Entry e, string character, string? modRoot)
    {
        while (true)
        {
            int version; CharacterAnimationFacts? had;
            lock (_lock) { version = e.Version; had = e.Facts; }
            CharacterAnimationFacts? facts = null;
            try
            {
                var mods = _importMods();
                facts = had != null && had.Stamps.SequenceEqual(StampsFor(_studio, character, modRoot, mods)) ? had : Read(_studio, character, modRoot, mods);
            }
            catch { }   // unreadable (no game dump): no answer, and no retry until something is invalidated
            bool news;
            lock (_lock)
            {
                if (e.Version != version) continue;   // invalidated while reading: what was read may already be old
                news = !ReferenceEquals(facts, e.Facts) || !e.Settled;
                e.Facts = facts; e.Settled = true; e.Loading = null;
            }
            if (news) Raise(character);
            return facts;
        }
    }

    void Raise(string character)
    {
        if (_disposed) return;
        if (_context != null) _context.Post(_ => { if (!_disposed) Changed?.Invoke(character); }, null);
        else Changed?.Invoke(character);
    }

    // ------------------------------------------------------------------ reading (any thread; never the UI's)

    /// The animation sets a character's actor pack lists, without opening them (kept after the first read).
    public static IReadOnlyList<string> SetsOf(Studio studio, string character) => ScheduleAnimations.SetsOf(studio, character);

    static string FileStamp(string file)
    {
        var fi = new FileInfo(file);
        return fi.Exists ? $"{fi.FullName}|{fi.LastWriteTimeUtc.Ticks}|{fi.Length}" : file + "|none";
    }

    static List<string> StampsFor(Studio studio, string character, string? modRoot, IReadOnlyList<ModTarget> mods)
    {
        var res = ScheduleAnimations.StampsFor(studio, character, modRoot);
        var sets = ScheduleAnimations.SetsOf(studio, character);
        foreach (var m in mods)
        {
            res.Add("mod|" + m.Name + "|" + m.Root);
            res.Add(FileStamp(Path.Combine(m.Root, SequenceSlots.FileName)));
            foreach (var s in sets) res.Add(ModdedRomfs.Stamp(studio, s, m.Root));
        }
        return res;
    }

    static readonly System.Collections.Concurrent.ConcurrentDictionary<string, (string Stamp, ImportedSet? Set)> ImportsKept = new(StringComparer.OrdinalIgnoreCase);

    /// What a mod's copy of a set adds to the game's (null: it has no copy, or the copy is the game's), kept by stamp.
    static ImportedSet? ImportsIn(Studio studio, ModTarget mod, string set)
    {
        if (ModdedRomfs.Override(mod.Root, set) == null) return null;
        string stamp = ModdedRomfs.Stamp(studio, set, mod.Root), key = mod.Root + "|" + set;
        if (ImportsKept.TryGetValue(key, out var have) && have.Stamp == stamp) return have.Set;
        var found = AnimImports.Find(studio, [(mod.Name, mod.Root)], [set]).FirstOrDefault();
        ImportsKept[key] = (stamp, found);
        return found;
    }

    /// Reads the answer now, on the calling thread (the CLI, tests, and the background reads of an instance).
    /// <paramref name="importMods"/>: the mods to look in for imported clips; none when null.
    public static CharacterAnimationFacts Read(Studio studio, string character, string? modRoot = null, IReadOnlyList<ModTarget>? importMods = null)
    {
        if (string.IsNullOrWhiteSpace(modRoot)) modRoot = null;
        var mods = importMods ?? [];
        var stamps = StampsFor(studio, character, modRoot, mods);   // taken before reading: a file replaced meanwhile shows next time
        var tables = ScheduleAnimations.For(studio, character, modRoot);
        var bindings = new List<BoundSlot>();
        var imported = new List<ImportedClip>();
        foreach (var m in mods)
        {
            var all = SequenceSlots.Load(m.Root);
            bindings.AddRange(all.Where(b => b.Character == character).Select(b => new BoundSlot(b, m.Name, m.Root)));
            foreach (var set in tables.Archives)
            {
                if (ImportsIn(studio, m, set) is not { } f) continue;
                // the copies made for spare sequences (any character's) are not imports of their own
                var copies = all.Where(b => b.Archive == set).Select(b => b.SlotClip).ToHashSet(StringComparer.Ordinal);
                foreach (var n in f.Added)
                {
                    if (copies.Contains(n) || imported.Any(c => c.Name == n)) continue;
                    var bound = all.FirstOrDefault(b => b.Character == character && b.Clip == n && b.Archive == set);
                    imported.Add(new ImportedClip(n, tables.SequencesPlaying(n), tables.HasSequences, m.Name, m.Root, set, bound));
                }
            }
        }
        imported.Sort((a, b) => string.CompareOrdinal(a.Name, b.Name));
        return new CharacterAnimationFacts(character, modRoot == null ? null : Path.GetFullPath(modRoot), tables, imported, bindings, stamps);
    }
}
