using System.Text.Json;
using System.Text.Json.Nodes;
using OotModStudio.Sound;

namespace OotModStudio.Sound.Audio;

/// What plays in a sound's place: another of the game's sounds (<see cref="Cue"/>) or a file the user imported
/// (<see cref="File"/>, a path inside the mod folder: &lt;mod&gt;/.audio-imports/…). Neither: the original sound.
public sealed record AudioPick(string? Cue, string? File)
{
    public static readonly AudioPick Original = new(null, null);
    public bool IsOriginal => Cue == null && File == null;
    public static AudioPick Of(string cue) => new(cue, null);
    public static AudioPick Imported(string modRelativeFile) => new(null, modRelativeFile);
}

/// One sound's stored choice: its pick and its lock (Randomize leaves a locked sound alone).
public sealed record AudioChoice(AudioPick Pick, bool Locked)
{
    public bool IsEmpty => Pick.IsOriginal && !Locked;
}

/// The audio editor's choices for one mod, kept in &lt;mod&gt;/.audio-choices.json (beside .voice-choices.json, outside
/// romfs, so never installed):
/// <code>
/// { "version": 1,
///   "sounds": { "BGM_Kokiri_Daytime_01": { "cue": "BGM_ZoraDomain", "locked": true },
///               "Vo_PlChild_Damage_S_01": { "file": ".audio-imports/Fem_vo_Link_6805.ogg" } },
///   "applied": [ "BGM_Kokiri_Daytime_01", … ] }
/// </code>
/// "applied" lists the sounds the last Apply changed, so the next one puts any that were reset back to the game's own.
/// Since 1.5.2 it also says where each edit came from (Characters › Audio or the Audio tab), so a change from one
/// that alters what the other set can be warned about (<see cref="AudioOverlap"/>):
/// <code>
///   "appliedFrom": { "BGM_Kokiri_Daytime_01": { "from": "audio-tab", "cue": "BGM_ZoraDomain" } },
///   "pending": { "Vo_PlChild_Damage_S_01": "characters" }
/// </code>
/// "appliedFrom": what each applied sound plays and which tab set it (a mod from before 1.5.2 has none: its applied
/// sounds are of unknown origin); "pending": the sounds changed since the last Apply and by which tab.
/// Empty choices are left out; the file is deleted when nothing is left. A bad file or entry reads as nothing.
/// Version 2 (1.5.3, review 3): each Apply writes only its own tab's pending edits (<see cref="ModSoundBanks"/>), so
/// a file from before 1.5.2 (no "appliedFrom", no "pending") has its picks that weren't applied read as pending from
/// Characters, the only place they could have been made then (<see cref="Legacy"/>); and an Apply first writes the
/// records it is about to make true with <c>"unfinished": true</c>, so one stopped part way (the app closed, the PC
/// went off) still knows every sound it may have written and the next Apply finishes it.
public sealed class AudioChoiceSet
{
    public const string FileName = ".audio-choices.json";
    public const string ImportFolder = ".audio-imports";
    public const int Version = 2;

    /// Written before 1.5.2: no origins and no pending edits were kept.
    public bool Legacy { get; private set; }
    /// The last Apply into the mod didn't finish (its banks may be part written): Apply again finishes it.
    public bool Unfinished { get; set; }

    public Dictionary<string, AudioChoice> Sounds { get; } = new(StringComparer.Ordinal);
    public SortedSet<string> Applied { get; } = new(StringComparer.Ordinal);
    /// What each applied sound plays and which tab set it (<see cref="AudioOrigin"/>; null: unknown, an older mod).
    public Dictionary<string, AppliedSound> AppliedFrom { get; } = new(StringComparer.Ordinal);
    /// Sounds changed since the last Apply, and which tab changed them.
    public Dictionary<string, string> Pending { get; } = new(StringComparer.Ordinal);

    public static string PathFor(string modRoot) => Path.Combine(modRoot, FileName);

    static readonly JsonSerializerOptions Json = new() { WriteIndented = true };

    public static AudioChoiceSet Load(string? modRoot)
    {
        var res = new AudioChoiceSet();
        if (string.IsNullOrWhiteSpace(modRoot) || !System.IO.File.Exists(PathFor(modRoot))) return res;
        try
        {
            if (JsonNode.Parse(System.IO.File.ReadAllText(PathFor(modRoot))) is not JsonObject root) return res;
            int version = root["version"] is JsonValue vv && vv.TryGetValue(out int vn) ? vn : 1;
            res.Legacy = version < Version && root["appliedFrom"] == null && root["pending"] == null;
            res.Unfinished = root["unfinished"] is JsonValue uv && uv.TryGetValue(out bool u) && u;
            if (root["sounds"] is JsonObject sounds)
                foreach (var (cue, n) in sounds)
                {
                    if (n is not JsonObject o) continue;
                    string? c = Str(o["cue"]), f = Str(o["file"]);
                    bool locked = o["locked"] is JsonValue lv && lv.TryGetValue(out bool l) && l;
                    var choice = new AudioChoice(new AudioPick(string.IsNullOrWhiteSpace(c) ? null : c, string.IsNullOrWhiteSpace(f) || c != null ? null : f), locked);
                    if (!choice.IsEmpty) res.Sounds[cue] = choice;
                }
            if (root["applied"] is JsonArray applied)
                foreach (var a in applied) if (Str(a) is { Length: > 0 } s) res.Applied.Add(s);
            if (root["appliedFrom"] is JsonObject from)
                foreach (var (cue, n) in from)
                {
                    if (n is not JsonObject o || !res.Applied.Contains(cue)) continue;
                    string? c = Str(o["cue"]), f = Str(o["file"]);
                    var pick = new AudioPick(string.IsNullOrWhiteSpace(c) ? null : c, string.IsNullOrWhiteSpace(f) || c != null ? null : f);
                    res.AppliedFrom[cue] = new AppliedSound(pick, AudioOrigin.Known(Str(o["from"])));
                }
            if (root["pending"] is JsonObject pending)
                foreach (var (cue, n) in pending)
                    if (AudioOrigin.Known(Str(n)) is { } o) res.Pending[cue] = o;
        }
        catch (Exception e) when (e is JsonException or IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            // kept aside before anything can save over it: its "applied" list is what puts changed sounds back
            var bad = new AudioChoiceSet();
            string? copy = null;
            try
            {
                copy = Path.Combine(modRoot, Mods.Backups.FolderName, DateTime.Now.ToString("yyyyMMdd-HHmmss"), FileName);
                Directory.CreateDirectory(Path.GetDirectoryName(copy)!);
                System.IO.File.Copy(PathFor(modRoot), copy, true);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { copy = null; }
            // no copy (the file is locked by another program, or no access): what it holds is kept nowhere else, so
            // this set is never saved over it (the next Save would have written an empty editor's choices there)
            bad.NotKept = copy == null;
            bad.ReadProblem = $"The audio choices in {FileName} couldn't be read ({e.Message}); they start empty"
                              + (copy != null ? $", and the file was kept as {Path.GetRelativePath(modRoot, copy)}."
                                              : $". No copy could be kept, so they won't be saved over it: close any program that has {FileName} open, then pick the mod again.");
            return bad;
        }
        return res;
    }

    /// Why the stored file couldn't be read (it was copied into .backups first); null when it read, or there was none.
    public string? ReadProblem { get; private set; }

    /// The stored file couldn't be read and no copy of it could be kept (it was locked): <see cref="Save"/> refuses,
    /// since writing (or deleting) it would lose records kept nowhere else. Reading the mod again clears it.
    bool NotKept { get; set; }

    public void Save(string modRoot)
    {
        if (string.IsNullOrWhiteSpace(modRoot)) throw new InvalidOperationException("Pick a working mod first: the audio choices are kept in it.");
        string file = PathFor(modRoot);
        if (NotKept && System.IO.File.Exists(file))
            throw new IOException($"{FileName} couldn't be read when the mod was opened (another program had it open) and no copy of it could be kept, so it wasn't saved over: what it holds would be lost. Close that program, then pick the mod again.");
        var keep = Sounds.Where(kv => !kv.Value.IsEmpty).OrderBy(kv => kv.Key, StringComparer.Ordinal).ToList();
        if (keep.Count == 0 && Applied.Count == 0 && !Unfinished) { if (System.IO.File.Exists(file)) System.IO.File.Delete(file); return; }   // pending resets of nothing applied mean nothing
        var sounds = new JsonObject();
        foreach (var (cue, c) in keep)
        {
            var o = new JsonObject();
            if (c.Pick.Cue != null) o["cue"] = c.Pick.Cue;
            else if (c.Pick.File != null) o["file"] = c.Pick.File;
            if (c.Locked) o["locked"] = true;
            sounds[cue] = o;
        }
        var root = new JsonObject { ["version"] = Version, ["sounds"] = sounds, ["applied"] = new JsonArray(Applied.Select(a => (JsonNode?)a).ToArray()) };
        var from = new JsonObject();
        foreach (var (cue, a) in AppliedFrom.Where(kv => Applied.Contains(kv.Key)).OrderBy(kv => kv.Key, StringComparer.Ordinal))
        {
            var o = new JsonObject();
            if (a.From != null) o["from"] = a.From;
            if (a.Pick.Cue != null) o["cue"] = a.Pick.Cue;
            else if (a.Pick.File != null) o["file"] = a.Pick.File;
            from[cue] = o;
        }
        if (from.Count > 0) root["appliedFrom"] = from;
        if (Pending.Count > 0)
        {
            var p = new JsonObject();
            foreach (var (cue, o) in Pending.OrderBy(kv => kv.Key, StringComparer.Ordinal)) p[cue] = o;
            root["pending"] = p;
        }
        if (Unfinished) root["unfinished"] = true;
        Directory.CreateDirectory(modRoot);
        // written beside it and moved over it: a crash never leaves half a file (its "applied" list puts sounds back)
        string tmp = file + ".writing";
        System.IO.File.WriteAllText(tmp, root.ToJsonString(Json));
        System.IO.File.Move(tmp, file, true);
        Legacy = false;
    }

    /// A copy (the records an Apply is about to write are made on one before the banks are).
    public AudioChoiceSet Clone()
    {
        var c = new AudioChoiceSet { Legacy = Legacy, Unfinished = Unfinished, ReadProblem = ReadProblem, NotKept = NotKept };
        foreach (var (k, v) in Sounds) c.Sounds[k] = v;
        c.Applied.UnionWith(Applied);
        foreach (var (k, v) in AppliedFrom) c.AppliedFrom[k] = v;
        foreach (var (k, v) in Pending) c.Pending[k] = v;
        return c;
    }

    static string? Str(JsonNode? n) => n is JsonValue v && v.TryGetValue(out string? s) ? s : null;
}

/// The audio editor's state over a catalog: each sound's pick and lock, with Reset, Lock and Randomize per sound, per
/// group of sounds and for all (Ship of Harkinian's audio editor). Saved per mod (<see cref="AudioChoiceSet"/>).
/// Pure data: no files are read but the choice file; <see cref="AudioWriter"/> writes the sounds.
public sealed class AudioEditorModel
{
    public AudioCatalog Catalog { get; }
    public string ModRoot { get; }
    readonly AudioChoiceSet _set;
    public bool Dirty { get; private set; }
    /// Raised after any change (on the calling thread).
    public event Action? Changed;

    public AudioEditorModel(AudioCatalog catalog, string modRoot)
    {
        Catalog = catalog;
        ModRoot = modRoot ?? "";
        _set = AudioChoiceSet.Load(ModRoot);
        // a stored pick the catalog no longer offers (another dump) is dropped
        foreach (var k in _set.Sounds.Keys.ToList())
            if (!catalog.ByCue.ContainsKey(k) || (_set.Sounds[k].Pick.Cue is { } c && !catalog.ByCue.ContainsKey(c))) _set.Sounds.Remove(k);
        // an applied sound with no record of what it plays (a mod from before 1.5.2): what the file says now, origin unknown
        foreach (var a in _set.Applied)
            if (!_set.AppliedFrom.ContainsKey(a)) _set.AppliedFrom[a] = new AppliedSound(PickOf(a), null);
        // before 1.5.2 the only audio editor was Characters › Audio: its picks not yet applied are Characters' edits
        // (an Apply writes only its own tab's, review AUD-C1)
        if (_set.Legacy)
            foreach (var (cue, c) in _set.Sounds)
                if (c.Pick != AppliedPickOf(cue) && !_set.Pending.ContainsKey(cue)) _set.Pending[cue] = AudioOrigin.Characters;
        VoiceTakes = LoadVoiceTakes(ModRoot);
    }

    /// The voice swap's takes in the mod (cue -> "bank|clip", .voice-applied.json), as read with the choices: what a
    /// sound the audio editor leaves Original plays there (review AUD-C2).
    public IReadOnlyDictionary<string, string> VoiceTakes { get; private set; }

    /// The last Apply into the mod didn't finish (AudioChoiceSet.Unfinished).
    public bool Unfinished => _set.Unfinished;

    static IReadOnlyDictionary<string, string> LoadVoiceTakes(string modRoot) =>
        string.IsNullOrWhiteSpace(modRoot) ? new Dictionary<string, string>()
        : VoiceApplied.Load(modRoot).Values.SelectMany(s => s.Takes).GroupBy(kv => kv.Key, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.First().Value, StringComparer.Ordinal);

    /// What the mod holds is read again (another writer may have changed it since this model was read: the voice swap
    /// let go of sounds, an Apply from elsewhere): the applied sounds and their origins, and the voice swap's takes.
    /// The user's edits not yet applied stay; a sound no longer applied and not edited since goes back to Original,
    /// one applied by another writer shows what it plays. Called by the sound-bank module before it decides.
    internal void ReloadApplied()
    {
        if (string.IsNullOrWhiteSpace(ModRoot)) return;
        var disk = AudioChoiceSet.Load(ModRoot);
        if (disk.ReadProblem == null)
        {
            foreach (var c in _set.Applied.Where(c => !disk.Applied.Contains(c) && !_set.Pending.ContainsKey(c)).ToList())
            {
                if (IsLocked(c)) _set.Sounds[c] = new AudioChoice(AudioPick.Original, true); else _set.Sounds.Remove(c);
            }
            foreach (var c in disk.Applied.Where(c => !_set.Pending.ContainsKey(c)))
            {
                var pick = disk.AppliedFrom.TryGetValue(c, out var a) ? a.Pick : disk.Sounds.GetValueOrDefault(c)?.Pick ?? AudioPick.Original;
                if (Catalog.ByCue.ContainsKey(c) && (pick.Cue == null || Catalog.ByCue.ContainsKey(pick.Cue)))
                {
                    var now = new AudioChoice(pick, IsLocked(c));
                    if (now.IsEmpty) _set.Sounds.Remove(c); else _set.Sounds[c] = now;
                }
            }
            _set.Applied.Clear();
            _set.Applied.UnionWith(disk.Applied);
            _set.AppliedFrom.Clear();
            foreach (var c in disk.Applied)
                _set.AppliedFrom[c] = disk.AppliedFrom.TryGetValue(c, out var a) ? a : new AppliedSound(disk.Sounds.GetValueOrDefault(c)?.Pick ?? AudioPick.Original, null);
            // a pending edit now equal to what is applied is nothing pending
            foreach (var c in _set.Pending.Keys.ToList()) if (PickOf(c) == AppliedPickOf(c)) _set.Pending.Remove(c);
            _set.Unfinished = disk.Unfinished;
        }
        VoiceTakes = LoadVoiceTakes(ModRoot);
        Changed?.Invoke();
    }

    /// The tab whose edits change the model now (<see cref="AudioOrigin"/>): the panel shown sets it before it edits.
    public string EditOrigin { get; set; } = AudioOrigin.Characters;

    public AudioChoiceSet Choices => _set;
    public IReadOnlyCollection<string> Applied => _set.Applied;

    public AudioPick PickOf(string cue) => _set.Sounds.TryGetValue(cue, out var c) ? c.Pick : AudioPick.Original;
    public bool IsLocked(string cue) => _set.Sounds.TryGetValue(cue, out var c) && c.Locked;
    public bool IsChanged(string cue) => !PickOf(cue).IsOriginal;
    public int ChangedCount => _set.Sounds.Count(kv => !kv.Value.Pick.IsOriginal);

    /// Sets the sound's pick (a compatible sound of the game, an imported file, or the original). A pick that isn't
    /// compatible is refused.
    public void Choose(string cue, AudioPick pick)
    {
        var target = Catalog.ByCue.GetValueOrDefault(cue) ?? throw new ArgumentException($"{cue} isn't in the audio catalog.");
        if (pick.Cue != null)
        {
            if (pick.Cue == cue) pick = AudioPick.Original;
            else if (!Catalog.ByCue.TryGetValue(pick.Cue, out var src) || !Catalog.Compatible(target, src))
                throw new ArgumentException($"{pick.Cue} can't play in {cue}'s place: {target.KindText} is needed.");
        }
        Set(cue, pick, IsLocked(cue));
        Changed?.Invoke();
    }

    public void Reset(string cue) { Set(cue, AudioPick.Original, IsLocked(cue)); Changed?.Invoke(); }

    public void SetLocked(string cue, bool locked) { Set(cue, PickOf(cue), locked); Changed?.Invoke(); }

    /// A random compatible sound for the sound (the original included), from <paramref name="seed"/>. Locked: unchanged.
    public void Randomize(string cue, int seed) => RandomizeAll([cue], seed);

    /// A random compatible sound for each unlocked one of <paramref name="cues"/>; the same seed and sounds always
    /// give the same picks (the sounds are taken in name order, one random stream).
    public void RandomizeAll(IEnumerable<string> cues, int seed)
    {
        var rnd = new Random(seed);
        foreach (var cue in cues.Distinct(StringComparer.Ordinal).OrderBy(c => c, StringComparer.Ordinal))
        {
            if (IsLocked(cue) || !Catalog.ByCue.TryGetValue(cue, out var target)) continue;
            var pool = Catalog.OptionsFor(target);
            if (pool.Count == 0) continue;
            // same category first: a song gets a song, a voice a voice, when there are any
            var same = pool.Where(e => e.Category == target.Category).ToList();
            var from = same.Count > 0 ? same : pool;
            Set(cue, AudioPick.Of(from[rnd.Next(from.Count)].Cue), false);
        }
        Changed?.Invoke();
    }

    public void ResetAll(IEnumerable<string> cues)
    {
        foreach (var c in cues) if (!IsLocked(c)) Set(c, AudioPick.Original, false);
        Changed?.Invoke();
    }

    public void LockAll(IEnumerable<string> cues, bool locked)
    {
        foreach (var c in cues) Set(c, PickOf(c), locked);
        Changed?.Invoke();
    }

    void Set(string cue, AudioPick pick, bool locked, string? origin = null)
    {
        var now = new AudioChoice(pick, locked);
        var was = _set.Sounds.GetValueOrDefault(cue);
        if (was == now || (was == null && now.IsEmpty)) return;
        if (now.IsEmpty) _set.Sounds.Remove(cue); else _set.Sounds[cue] = now;
        // a new pick (not a lock alone) is the editing tab's: back at what is applied, it is nothing pending
        if ((was?.Pick ?? AudioPick.Original) != pick)
        {
            if (pick == AppliedPickOf(cue)) _set.Pending.Remove(cue);
            else _set.Pending[cue] = origin ?? EditOrigin;
        }
        Dirty = true;
    }

    /// What the mod plays for the sound now as the last Apply wrote it (Original: not applied).
    public AudioPick AppliedPickOf(string cue) =>
        _set.AppliedFrom.TryGetValue(cue, out var a) ? a.Pick : _set.Applied.Contains(cue) ? PickOf(cue) : AudioPick.Original;

    /// Which tab set the applied sound (null: not applied, or applied by an older version: unknown).
    public string? AppliedOriginOf(string cue) => _set.AppliedFrom.TryGetValue(cue, out var a) ? a.From : null;

    /// The tab that changed the sound since the last Apply (null: unchanged since).
    public string? PendingOriginOf(string cue) => _set.Pending.GetValueOrDefault(cue);

    /// "Keep the other tab's": the sound goes back to what the last Apply wrote for it, nothing pending.
    public void KeepApplied(string cue)
    {
        Set(cue, AppliedPickOf(cue), IsLocked(cue));
        _set.Pending.Remove(cue);
        Changed?.Invoke();
    }

    /// Copies a file the user picked into &lt;mod&gt;/.audio-imports (so the mod keeps it) and picks it for the sound.
    /// Returns the copy's path inside the mod.
    public string Import(string cue, string file)
    {
        if (string.IsNullOrWhiteSpace(ModRoot)) throw new InvalidOperationException("Pick a working mod first: imported sounds are kept in it.");
        string dir = Path.Combine(ModRoot, AudioChoiceSet.ImportFolder);
        Directory.CreateDirectory(dir);
        string name = Path.GetFileName(file);
        string dest = Path.Combine(dir, name);
        if (!string.Equals(Path.GetFullPath(dest), Path.GetFullPath(file), StringComparison.OrdinalIgnoreCase))
        {
            if (File.Exists(dest) && !File.ReadAllBytes(dest).AsSpan().SequenceEqual(File.ReadAllBytes(file)))
                dest = Path.Combine(dir, $"{Path.GetFileNameWithoutExtension(name)}-{Guid.NewGuid().ToString("N")[..6]}{Path.GetExtension(name)}");
            File.Copy(file, dest, true);
        }
        string rel = Path.GetRelativePath(ModRoot, dest).Replace('\\', '/');
        Set(cue, AudioPick.Imported(rel), IsLocked(cue));
        Changed?.Invoke();
        return rel;
    }

    /// Puts a pick and lock on this model as they are: a file picked for another mod stays where it is (by its full
    /// path) and is copied into this mod only when it is saved or applied (<see cref="TakeInFiles"/>), never just
    /// because the working mod changed.
    public void Carry(string cue, AudioPick pick, bool locked, string? origin = null)
    {
        if (!Catalog.ByCue.ContainsKey(cue) || (pick.Cue is { } c && !Catalog.ByCue.ContainsKey(c))) return;
        Set(cue, pick, locked, origin);
        Changed?.Invoke();
    }

    /// Copies the files picked from outside this mod (carried over from another one) into its .audio-imports.
    internal void TakeInFiles()
    {
        if (string.IsNullOrWhiteSpace(ModRoot)) return;
        string root = Path.GetFullPath(ModRoot).TrimEnd(Path.DirectorySeparatorChar, '/') + Path.DirectorySeparatorChar;
        foreach (var (cue, c) in _set.Sounds.ToList())
            if (c.Pick.File is { } f && Path.IsPathRooted(f) && File.Exists(f) && !Path.GetFullPath(f).StartsWith(root, StringComparison.OrdinalIgnoreCase))
            {
                // the copy is the same edit: it stays the place's it was (an Apply from the other place doesn't take it)
                var was = _set.Pending.GetValueOrDefault(cue);
                Import(cue, f);
                if (was != null && _set.Pending.ContainsKey(cue)) _set.Pending[cue] = was;
            }
    }

    public void Save()
    {
        TakeInFiles();
        _set.Save(ModRoot);
        Dirty = false;
    }

    /// After an Apply (<see cref="ModSoundBanks"/>): the sounds of <paramref name="plan"/>'s layer are what the mod
    /// plays now. A sound the Apply wrote is the tab's whose edit it is (the one pending, else the one that set it
    /// before when unchanged, else the applying tab); a sound it didn't touch keeps whoever set it. Only the Apply's
    /// own pending edits are done: the other tab's stay pending (review AUD-C1).
    internal void MarkApplied(AudioApplyPlan plan)
    {
        var final = Marked(plan);
        _set.Applied.Clear();
        _set.Applied.UnionWith(final.Applied);
        _set.AppliedFrom.Clear();
        foreach (var (k, v) in final.AppliedFrom) _set.AppliedFrom[k] = v;
        _set.Pending.Clear();
        foreach (var (k, v) in final.Pending) _set.Pending[k] = v;
        _set.Unfinished = false;
    }

    /// The records <see cref="MarkApplied(AudioApplyPlan)"/> makes, on a copy.
    AudioChoiceSet Marked(AudioApplyPlan plan)
    {
        var set = _set.Clone();
        var before = new Dictionary<string, AppliedSound>(_set.AppliedFrom, StringComparer.Ordinal);
        set.Applied.Clear();
        set.AppliedFrom.Clear();
        foreach (var (c, pick) in plan.Layer)
        {
            set.Applied.Add(c);
            string? from;
            if (!plan.InScope.Contains(c)) from = before.TryGetValue(c, out var kept) ? kept.From : plan.Origin;
            else if (_set.Pending.TryGetValue(c, out var p)) from = p;
            else from = before.TryGetValue(c, out var b) && b.Pick == pick ? b.From : plan.Origin ?? EditOrigin;
            set.AppliedFrom[c] = new AppliedSound(pick, from);
        }
        foreach (var c in plan.InScope) set.Pending.Remove(c);
        set.Unfinished = false;
        return set;
    }

    /// Before the banks are written: the records as the Apply will leave them, with the sounds it puts back still
    /// listed as applied (and still pending), and "unfinished" set. Stopped part way, the next Apply then knows every
    /// sound that may be in the banks and puts back what has to go (review AUD-B2).
    internal void SaveJournal(AudioApplyPlan plan)
    {
        if (string.IsNullOrWhiteSpace(ModRoot)) return;
        var j = Marked(plan);
        foreach (var c in plan.Restore)
        {
            j.Applied.Add(c);
            if (_set.AppliedFrom.TryGetValue(c, out var a)) j.AppliedFrom[c] = a;
            if (_set.Pending.TryGetValue(c, out var p)) j.Pending[c] = p;
        }
        j.Unfinished = true;
        j.Save(ModRoot);
    }

    /// After an Apply from <paramref name="origin"/>'s tab: <paramref name="cues"/> are what the mod's sounds are now,
    /// each with the tab whose edit it is (the one pending, else the one that set it before, else the applying tab).
    /// Every pending edit counts as applied (the records as an Apply of everything leaves them; tests use it).
    internal void MarkApplied(IEnumerable<string> cues, string? origin = null)
    {
        var before = new Dictionary<string, AppliedSound>(_set.AppliedFrom, StringComparer.Ordinal);
        _set.Applied.Clear();
        _set.AppliedFrom.Clear();
        foreach (var c in cues)
        {
            _set.Applied.Add(c);
            // unchanged since it was applied: whoever set it (unknown stays unknown); else the applying tab
            string? from = _set.Pending.TryGetValue(c, out var p) ? p : before.TryGetValue(c, out var b) && b.Pick == PickOf(c) ? b.From : origin ?? EditOrigin;
            _set.AppliedFrom[c] = new AppliedSound(PickOf(c), from);
        }
        _set.Pending.Clear();
    }
}

/// Who set a sound in a mod: Characters (the Audio sub-tab) or the Audio tab, kept with the audio editor's choices;
/// and, worked out by the sound-bank module (<see cref="ModSoundBanks"/>), never stored there: the voice swap (its
/// takes, .voice-applied.json) and the mod's own files (a sound in the mod's bank no editor's record claims). Null:
/// applied by a version that kept no origin ("an earlier version").
public static class AudioOrigin
{
    public const string Characters = "characters";
    public const string AudioTab = "audio-tab";
    public const string VoiceSwap = "voice-swap";
    public const string Mod = "mod";

    /// The stored word as one of the two kept in .audio-choices.json (anything else: null, unknown).
    public static string? Known(string? s) => s is Characters or AudioTab ? s : null;

    /// "the Audio tab" / "Characters" / "the voice swap" / "the mod's own files" / "an earlier version".
    public static string Name(string? origin) => origin switch
    {
        AudioTab => "the Audio tab", Characters => "Characters", VoiceSwap => "the voice swap", Mod => "the mod's own files", _ => "an earlier version",
    };

    public static string Other(string origin) => origin == AudioTab ? Characters : AudioTab;
}

/// An applied sound: what it plays (as the Apply wrote it) and which tab set it (null: unknown).
public sealed record AppliedSound(AudioPick Pick, string? From);
