using System.IO.Hashing;
using System.Text;
using System.Text.Json;
using OotModStudio.Containers;
using OotModStudio.Mods;
using OotModStudio.Workspace;

namespace OotModStudio.Dialogue;

/// The studio's text layer (1.5.3): the user's own text and dialogue edits, kept by the app instead of in a mod.
/// It is not a mod and has no switch: every install puts it on top of the mods that are on (see
/// <see cref="Deployer.ApplyTextLayer"/>), so the lines it changes read the user's way whatever the mods say, and every
/// other line keeps the mods' (or the game's) text.
///
/// Where: &lt;library&gt;\.studio\text-layer\Product.&lt;N&gt;.json, one file per game version (N: the number in the
/// game's message archives' names, Mals/USen.Product.N.sarc.zs). The library folder is the user's, so the layer moves,
/// is backed up and is shared with the library, and an app update (a new "OoT Mod Studio &lt;ver&gt;" folder, a new
/// %LOCALAPPDATA% profile) never loses it. The library skips folders whose name starts with '.', so it is never a mod.
///
/// What: a list of changes against the game's own message archives, by language, message file and label (one entry
/// per line: its text as markup to read, and its bytes, which are what is applied). Whole archives are never kept.
public sealed class TextLayer
{
    public const int FormatVersion = 1;
    public const string Folder = ".studio";

    /// One line of the layer. Text: the line as markup (what the user typed); Bytes: the same, as the message file
    /// stores it (base64), applied as it is. Added: the label is the user's own (the game and the mod shown had none).
    public sealed record Message(string Language, string File, string Label, string Text, string? Bytes = null, bool Added = false)
    {
        /// The line's bytes, worked out from <see cref="Bytes"/> (or the markup). Not written to the file: it was,
        /// as a second copy of Bytes, and writing it threw for an entry kept as unusable (TXT-B7). A file that
        /// still has it reads the same: it is ignored.
        [System.Text.Json.Serialization.JsonIgnore]
        public byte[] Data => Bytes != null ? Convert.FromBase64String(Bytes) : MsbtMarkup.FromMarkup(Text);
        internal string Key => KeyOf(Language, File, Label);
    }

    sealed class Shape
    {
        public int Version { get; set; } = FormatVersion;
        public string Game { get; set; } = "";
        public List<Message?> Messages { get; set; } = [];
    }

    static readonly JsonSerializerOptions Json = new() { WriteIndented = true };

    readonly object _lock = new();
    readonly List<Message> _messages = [];
    /// Entries of the file that can't be used (bad base64 or markup, no label …), with why. They are never applied,
    /// and a save writes them back as they were, so a hand edit gone wrong is not lost (TXT-B7).
    readonly List<(Message Entry, string Why)> _unusable = [];
    /// The read of this version's file: what <see cref="Save"/> writes over (null: in memory, or refused in a test run).
    LibraryRead? _read;
    /// The read that couldn't be made sense of (this version's file, or the one carried over): while it is set the
    /// layer's lines are not known, so nothing is saved (TXT-B1).
    LibraryRead? _blocked;

    /// "Product.110": the game version the layer is for.
    public string Game { get; }
    /// The file it is kept in; null: in memory (tests, screenshots, no library).
    public string? File { get; }
    /// The library folder it belongs to (null: in memory).
    public string? Library { get; }
    /// Read from another game version's file (none for this version yet): the next save writes this version's.
    public string? CarriedFrom { get; private set; }
    /// Why the layer's file could not be read (locked by a sync tool, no access, or not valid JSON: a copy is then
    /// kept beside it as .unreadable), as a sentence for the user (<see cref="LibraryRead.Problem"/>); null when it
    /// was read. While it is set the layer shows no lines, and that is NOT "the layer is empty": <see cref="Save"/>
    /// is refused, so the lines in the file can't be written over (TXT-B1).
    public string? Problem => _blocked?.Problem;
    /// The layer may be saved (it was read, or there is no file yet). False while <see cref="Problem"/> is set.
    public bool CanSave => _blocked == null;
    /// The file's entries that can't be used and were left out, each "USen EventFlowMsg/X:Talk_01 (why)" (TXT-B7).
    public IReadOnlyList<string> Skipped { get { lock (_lock) return _unusable.Select(u => $"{NameOf(u.Entry)} ({u.Why})").ToList(); } }
    /// One sentence naming the skipped entries; null when there are none.
    public string? SkippedNote
    {
        get
        {
            var s = Skipped;
            if (s.Count == 0) return null;
            return $"{s.Count} line{(s.Count == 1 ? "" : "s")} of your text layer can't be used and {(s.Count == 1 ? "was" : "were")} left out: {string.Join("; ", s.Take(4))}{(s.Count > 4 ? $"; … ({s.Count - 4} more)" : "")}. " +
                   $"{(s.Count == 1 ? "It is" : "They are")} kept in {Path.GetFileName(File ?? "the layer")} as {(s.Count == 1 ? "it is" : "they are")}; save the line again on the Lines page (Schedules) to replace {(s.Count == 1 ? "it" : "them")}.";
        }
    }

    static string NameOf(Message m) =>
        string.IsNullOrEmpty(m.Label) || string.IsNullOrEmpty(m.File) ? "an entry with no message file or label"
        : $"{(string.IsNullOrEmpty(m.Language) ? "(no language)" : m.Language)} {DialogueStore.Reference(m.File, m.Label)}";

    TextLayer(string game, string? file, string? library) { Game = game; File = file; Library = library; }

    // ------------------------------------------------------------------ where

    /// &lt;library&gt;\.studio\text-layer
    public static string FolderOf(string libraryRoot) => Path.Combine(libraryRoot, Folder, "text-layer");

    public static string FileOf(string libraryRoot, string game) => Path.Combine(FolderOf(libraryRoot), game + ".json");

    /// The game version the dump's text is ("Product.110": the newest message archive's number); null without one.
    public static string? GameOf(VanillaStore? vanilla)
    {
        if (vanilla == null) return null;
        int best = -1;
        foreach (var (_, path) in DialogueStore.ArchivesOf(vanilla))
            if (DialogueStore.ArchiveVersion(path) is int v && v > best) best = v;
        return best < 0 ? null : "Product." + best;
    }

    /// In a test run the layer is read and written only under the temp folder (or the test's own output): a test
    /// never reads or changes the user's layer. Null when it may.
    static string? Refusal(string libraryRoot) => StudioConfig.RunningUnderTests ? TargetGuard.Refusal(libraryRoot) : null;

    /// The layer of a library for a game version (empty when there is none yet). Never throws for a missing or
    /// unreadable file: an unreadable one leaves the layer without lines and <see cref="Problem"/> says why (and
    /// <see cref="Save"/> is then refused). Read through <see cref="LibraryFile"/>; the parsed file is kept by the
    /// size and time of the layer's files, so opening it again reads nothing while they stay as they are.
    ///
    /// Which file: this version's when it is there, even with no lines in it ("empty on purpose": the user emptied a
    /// layer carried from another version, TXT-B2); else the newest other version's is carried over
    /// (<see cref="CarriedFrom"/>: the lines are by label), and the next save writes this version's.
    public static TextLayer Open(string libraryRoot, string game)
    {
        string root = PathsEqual.Full(libraryRoot);
        var layer = new TextLayer(game, FileOf(root, game), root);
        if (Refusal(root) != null) return layer;   // a test pointed at a real library: nothing is read
        string file = layer.File!, stamp = StampOf(root);
        Parsed? parsed;
        lock (ParseCache) if (!ParseCache.TryGetValue(file, out parsed) || parsed.Stamp != stamp || stamp == "?") parsed = null;
        if (parsed == null)
        {
            parsed = ReadFiles(root, game, file, stamp);
            // kept only when it was read whole and nothing changed meanwhile; a file that couldn't be read is tried again every time
            if (parsed.Blocked == null && stamp != "?" && StampOf(root) == stamp)
                lock (ParseCache) { if (ParseCache.Count >= 8) ParseCache.Clear(); ParseCache[file] = parsed; }
        }
        layer._read = parsed.Read;
        layer._blocked = parsed.Blocked;
        layer.CarriedFrom = parsed.CarriedFrom;
        layer._messages.AddRange(parsed.Good);
        layer._unusable.AddRange(parsed.Bad);
        return layer;
    }

    /// One parse of a library's layer for a game version, as the files were at <see cref="Stamp"/>.
    sealed record Parsed(string Stamp, LibraryRead Read, LibraryRead? Blocked, string? CarriedFrom, List<Message> Good, List<(Message, string)> Bad);

    static readonly Dictionary<string, Parsed> ParseCache = new(StringComparer.OrdinalIgnoreCase);

    /// How many times a layer was read from its files (not answered from the kept parse): for tests.
    internal static int FileReads;

    static Shape Parse(string text)
    {
        if (string.IsNullOrWhiteSpace(text)) return new Shape();   // an empty file: a layer with no lines
        try
        {
            var shape = JsonSerializer.Deserialize<Shape>(text) ?? new Shape();
            shape.Messages ??= [];
            return shape;
        }
        catch (NotSupportedException e) { throw new InvalidDataException(e.Message, e); }
    }

    static Parsed ReadFiles(string root, string game, string file, string stamp)
    {
        Interlocked.Increment(ref FileReads);
        var read = LibraryFile.Read(file, Parse, isEmpty: s => s.Messages.Count == 0);
        if (read.Unreadable) return new Parsed(stamp, read, read, null, [], []);
        var shape = read.Value;
        string? carried = null;
        if (read.Missing && OtherVersions(root, game).FirstOrDefault() is { } other)
        {
            // no file for this version yet: the newest other version's is carried over (the lines are by label)
            var theirs = LibraryFile.Read(other, Parse, isEmpty: s => s.Messages.Count == 0);
            if (theirs.Unreadable) return new Parsed(stamp, read, theirs, null, [], []);
            if (theirs.Found) { shape = theirs.Value; carried = Path.GetFileNameWithoutExtension(other); }
        }
        var good = new List<Message>();
        var bad = new List<(Message, string)>();
        foreach (var raw in shape?.Messages ?? [])
        {
            if (raw == null) continue;
            if (Unusable(raw) is { } why) { bad.Add((raw, why)); continue; }
            var m = raw with { File = DialogueStore.FileName(raw.File) };
            int i = good.FindIndex(x => x.Key == m.Key);
            if (i >= 0) good[i] = m; else good.Add(m);
        }
        return new Parsed(stamp, read, null, carried, good, bad);
    }

    /// Why an entry of the file can't be used (null: it can): checked once, when the file is read, so one bad entry
    /// never fails the install check or the Talk tab for the others (TXT-B7).
    static string? Unusable(Message m)
    {
        if (string.IsNullOrEmpty(m.Language) || string.IsNullOrEmpty(m.File) || string.IsNullOrEmpty(m.Label)) return "it has no language, message file or label";
        try
        {
            if (m.Bytes != null) _ = Convert.FromBase64String(m.Bytes);
            else if (m.Text == null) return "it has no text";
            else _ = MsbtMarkup.FromMarkup(m.Text);
            return null;
        }
        catch (FormatException e) { return m.Bytes != null ? "its bytes are not valid base64" : "its text is not valid markup: " + e.Message; }
    }

    /// The layer files of the other game versions, newest first.
    static IEnumerable<string> OtherVersions(string root, string game)
    {
        string dir = FolderOf(root);
        if (!Directory.Exists(dir)) return [];
        return Directory.EnumerateFiles(dir, "Product.*.json")
            .Where(f => !Path.GetFileNameWithoutExtension(f).Equals(game, StringComparison.OrdinalIgnoreCase))
            .Select(f => (File: f, N: int.TryParse(Path.GetFileNameWithoutExtension(f)["Product.".Length..], out int n) ? n : -1))
            .Where(x => x.N >= 0).OrderByDescending(x => x.N).Select(x => x.File).ToList();
    }

    /// A layer that is never written anywhere.
    public static TextLayer InMemory(string game = "") => new(game, null, null);

    static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Studio, TextLayer> TestLayers = new();

    /// The layer the app edits: the library's, for the dump's game version. Null without a game dump. In a test run
    /// each Studio gets one in memory instead, so a window test never writes a file (tests that want a file give one).
    public static TextLayer? For(Studio studio)
    {
        string? game;
        try { game = GameOf(studio.Vanilla); } catch (Exception e) when (e is IOException or InvalidDataException) { return null; }
        if (game == null) return null;
        if (StudioConfig.RunningUnderTests) return TestLayers.GetValue(studio, _ => InMemory(game));
        return Open(studio.Library.Root, game);
    }

    /// What identifies the layer files of a library as they are on disk now (size and time of each), for keys that
    /// must change when the layer does (the install check's plan key). "" when there is none.
    public static string StampOf(string? libraryRoot)
    {
        if (string.IsNullOrWhiteSpace(libraryRoot)) return "";
        try
        {
            var dir = new DirectoryInfo(FolderOf(libraryRoot));
            if (!dir.Exists) return "";
            return string.Join("|", dir.EnumerateFiles("*.json").OrderBy(f => f.Name, StringComparer.OrdinalIgnoreCase).Select(f => $"{f.Name}*{f.Length}*{f.LastWriteTimeUtc.Ticks}"));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return "?"; }
    }

    // ------------------------------------------------------------------ the lines

    static string KeyOf(string language, string file, string label) => language + "|" + DialogueStore.FileName(file) + "|" + label;

    public IReadOnlyList<Message> Messages { get { lock (_lock) return _messages.ToList(); } }
    public int Count { get { lock (_lock) return _messages.Count; } }
    public bool IsEmpty => Count == 0;

    /// The languages the layer has lines for.
    public IReadOnlyList<string> Languages { get { lock (_lock) return _messages.Select(m => m.Language).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToList(); } }

    public IReadOnlyList<Message> Of(string language) { lock (_lock) return _messages.Where(m => m.Language == language).ToList(); }

    public Message? Find(string language, string file, string label)
    {
        string key = KeyOf(language, file, label);
        lock (_lock) return _messages.FirstOrDefault(m => m.Key == key);
    }

    /// Puts a line in the layer (the one with its language, file and label is replaced). Saved by <see cref="Save"/>.
    public void Set(Message m)
    {
        if (string.IsNullOrEmpty(m.Language) || string.IsNullOrEmpty(m.File) || string.IsNullOrEmpty(m.Label)) throw new ArgumentException("A text layer line needs a language, a message file and a label.");
        lock (_lock)
        {
            m = m with { File = DialogueStore.FileName(m.File) };
            SetCore(m);
            _unusable.RemoveAll(u => SameLine(u.Entry, m.Key));   // the line was given again: the unusable entry is replaced
        }
    }

    static bool SameLine(Message entry, string key) =>
        !string.IsNullOrEmpty(entry.Language) && !string.IsNullOrEmpty(entry.File) && !string.IsNullOrEmpty(entry.Label) && entry.Key == key;

    /// A line from bytes: its markup is worked out for reading.
    public void Set(string language, string file, string label, byte[] bytes, bool added) =>
        Set(new Message(language, DialogueStore.FileName(file), label, MsbtMarkup.ToMarkup(bytes), Convert.ToBase64String(bytes), added));

    void SetCore(Message m)
    {
        int i = _messages.FindIndex(x => x.Key == m.Key);
        if (i >= 0) _messages[i] = m; else _messages.Add(m);
    }

    /// Takes a line out of the layer: the next install shows the mods' (or the game's) text for it again.
    public bool Remove(string language, string file, string label)
    {
        string key = KeyOf(language, file, label);
        lock (_lock) return _messages.RemoveAll(m => m.Key == key) + _unusable.RemoveAll(u => SameLine(u.Entry, key)) > 0;
    }

    /// The layer's file was written (the library folder it belongs to): what is waiting to be installed changed.
    public static event Action<string>? Saved;

    /// Writes the layer (in memory: nothing is written), through <see cref="LibraryFile"/>: atomically, and never over
    /// a file that couldn't be read. Throws <see cref="LibraryFileUnreadableException"/> (an IOException whose
    /// message is a sentence for the user), writing nothing, while <see cref="Problem"/> is set (TXT-B1).
    ///
    /// A layer with no lines: its file is removed, so a library without edits has none; but when another game
    /// version's layer file is there (this one was carried from it, or would be at the next open), an empty file for
    /// this version is written instead, so the emptied layer stays empty (TXT-B2).
    /// Refused in a test run for a library outside the temp folder.
    public void Save()
    {
        if (File == null) return;
        if (Refusal(Library!) is { } why) throw new InvalidOperationException($"Refused to write the text layer at '{File}' during a test run: {why}.");
        EnsureCanSave();
        Shape shape;
        lock (_lock)
            shape = new Shape
            {
                Game = Game,
                Messages = [.. _messages.OrderBy(m => m.Language, StringComparer.Ordinal).ThenBy(m => m.File, StringComparer.Ordinal).ThenBy(m => m.Label, StringComparer.Ordinal), .. _unusable.Select(u => u.Entry)],
            };
        var read = _read ?? LibraryFile.Read(File, Parse, isEmpty: s => s.Messages.Count == 0);
        if (read.Unreadable) { _blocked = read; throw new LibraryFileUnreadableException(read); }
        if (shape.Messages.Count == 0 && CarriedFrom == null && !OtherVersions(Library!, Game).Any()) LibraryFile.Delete(read);
        else LibraryFile.Save(read, JsonSerializer.Serialize(shape, Json));
        _read = read;
        CarriedFrom = null;
        lock (ParseCache) ParseCache.Remove(File);
        try { Saved?.Invoke(Library!); } catch (Exception) { }
    }

    /// Throws <see cref="LibraryFileUnreadableException"/> while the layer's file couldn't be read (see
    /// <see cref="Problem"/>): for a caller that is about to change the layer and save it.
    public void EnsureCanSave()
    {
        if (_blocked != null) throw new LibraryFileUnreadableException(_blocked);
    }

    /// A hash of one language's lines (cache keys: the same lines give the same installed archive).
    public ulong HashOf(string language)
    {
        var h = new XxHash64();
        foreach (var m in Of(language).OrderBy(m => m.File, StringComparer.Ordinal).ThenBy(m => m.Label, StringComparer.Ordinal))
        {
            h.Append(Encoding.UTF8.GetBytes(m.File + "\0" + m.Label + "\0"));
            h.Append(m.Data);
            h.Append([0]);
        }
        return h.GetCurrentHashAsUInt64();
    }

    // ------------------------------------------------------------------ applying

    /// What putting the layer on one archive came to. OverMods: lines the archive (a mod's copy) already changed
    /// from the game's, which the user's text now replaces. Missing: message files the archive doesn't have.
    public sealed record Applied(int Lines, int Added, int OverMods, IReadOnlyList<string> Missing)
    {
        /// Message files whose lines couldn't be put in, each "EventFlowMsg/X.msbt (why)": the file is left as it
        /// was and the other files' lines are put in all the same (TXT-B5).
        public IReadOnlyList<string> Failed { get; init; } = [];
        /// How many lines those files held.
        public int FailedLines { get; init; }
    }

    /// One language's archive (plain SARC) with the layer's lines put in: changed labels set, new labels added at the
    /// end of their file. <paramref name="gameMember"/>: the game's own copy of a message file (null when the archive
    /// is the game's), to tell which lines a mod changed too. A message file that can't take its lines (it can't be
    /// read; or a new line for a file with one record per text, <see cref="MsbtFile.PerTextSection"/>) is left as it
    /// was and named in <see cref="Applied.Failed"/>: one such file never drops the language's other lines.
    public byte[] ApplyToArchive(byte[] plainSarc, string language, Func<string, byte[]?>? gameMember, out Applied applied)
    {
        var lines = Of(language);
        var members = GameSarc.Read(plainSarc);
        var replaced = new Dictionary<string, byte[]>(StringComparer.Ordinal);
        int n = 0, added = 0, over = 0, failedLines = 0;
        var missing = new List<string>();
        var failed = new List<string>();
        foreach (var g in lines.GroupBy(m => m.File, StringComparer.Ordinal).OrderBy(g => g.Key, StringComparer.Ordinal))
        {
            if (!members.TryGetValue(g.Key, out var data)) { missing.Add(g.Key); continue; }
            int fn = 0, fAdded = 0, fOver = 0;
            try
            {
                var msbt = MsbtFile.Parse(data);
                MsbtFile? game = null; bool gameRead = false;
                foreach (var m in g.OrderBy(m => m.Label, StringComparer.Ordinal))
                {
                    var bytes = m.Data;
                    var before = msbt.Get(m.Label);
                    if (before != null && gameMember != null && !before.AsSpan().SequenceEqual(bytes))
                    {
                        if (!gameRead) { gameRead = true; try { if (gameMember(g.Key) is { } gm) game = MsbtFile.Parse(gm); } catch (Exception e) when (e is InvalidDataException or NotSupportedException or IndexOutOfRangeException or ArgumentException) { } }
                        var theirs = game?.Get(m.Label);
                        if (theirs == null || !theirs.AsSpan().SequenceEqual(before)) fOver++;
                    }
                    if (before != null) msbt.Set(m.Label, bytes); else { msbt.Add(m.Label, bytes); fAdded++; }
                    fn++;
                }
                replaced[g.Key] = msbt.Write();
                n += fn; added += fAdded; over += fOver;
            }
            catch (Exception e) when (e is InvalidDataException or NotSupportedException or ArgumentException or FormatException or KeyNotFoundException or IndexOutOfRangeException)
            {
                failed.Add($"{g.Key} ({e.Message})");
                failedLines += g.Count();
            }
        }
        applied = new Applied(n, added, over, missing) { Failed = failed, FailedLines = failedLines };
        return replaced.Count == 0 ? plainSarc : GameSarc.ReplaceMembers(plainSarc, replaced);
    }

    /// Puts the layer's lines of the store's language on a freshly loaded store, as its text (not as edits): the
    /// Talk tab then shows what the game will show after the next install. Returns how many lines were put on.
    public int ApplyTo(DialogueStore store)
    {
        int n = 0;
        foreach (var m in Of(store.Language))
        {
            try { if (store.PutLayer(m.File, m.Label, m.Data)) n++; }
            catch (Exception e) when (e is FormatException or ArgumentException) { }
        }
        return n;
    }
}
