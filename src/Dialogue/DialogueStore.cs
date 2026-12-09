using System.Text.RegularExpressions;
using OotModStudio.Mods;
using OotModStudio.Containers;

namespace OotModStudio.Dialogue;

/// One line of dialogue: a label of a message file, with its text as bytes, as editable markup and as plain words.
public sealed class DialogueLine
{
    byte[] _bytes;
    string? _markup, _plain, _preview;

    internal DialogueLine(string file, string label, byte[] bytes, byte[]? original, int order)
    {
        File = file; Label = label; _bytes = bytes; Original = original; Order = order; Beneath = original;
    }

    /// The archive member, e.g. "EventFlowMsg/Npc_Hylia_Malon_Adult.msbt".
    public string File { get; }
    public string Label { get; }
    /// Position in the file (text-table order; added lines come last).
    public int Order { get; }
    /// The text as last written/loaded; null for a line added in this session.
    internal byte[]? Original { get; set; }

    public byte[] Bytes
    {
        get => _bytes;
        internal set { _bytes = value; _markup = null; _plain = null; _preview = null; }
    }

    /// The game's own text of this line; null: the game has no such line (a mod or this session added it).
    internal byte[]? Game { get; set; }

    /// The text under the text layer: the line as the mod shown (or the game) has it; null when it has no such line
    /// (added here or by the layer).
    internal byte[]? Beneath { get; set; }

    /// The line's saved text comes from the studio's text layer (<see cref="TextLayer"/>): the next install puts it
    /// on top of the mods.
    public bool Layered { get; internal set; }

    /// Who supplies the line's text under the layer, when it reads differently from the game's (the mod shown, the
    /// dialogue swap that wrote it, or the mod that wins it "in the game"; see <see cref="GameText"/>). Null: the
    /// game's own text, a line added here, or not known.
    public LineOrigin? Origin { get; internal set; }

    /// The text under the text layer as markup (null: the mod shown and the game have no such line).
    public string? BeneathMarkup => Beneath == null ? null : MsbtMarkup.ToMarkup(Beneath);

    /// Added in this session and not written yet.
    public bool Added => Original == null;
    /// Reads differently than in the game: edited here, added, or already changed by the mod the archive was read
    /// from. (<see cref="Edited"/> is about the loaded archive; this is about the game's.)
    public bool Altered => Game == null || !_bytes.AsSpan().SequenceEqual(Game);
    /// The text as it was loaded (or last written), as markup; null for a line added in this session.
    public string? LoadedMarkup => Original == null ? null : MsbtMarkup.ToMarkup(Original);
    /// The game's own text as markup; null when the game has no such line.
    public string? GameMarkup => Game == null ? null : MsbtMarkup.ToMarkup(Game);
    /// Differs from what is in the archive (added lines count; so does a line of the text layer only, marked to come
    /// out of it at the next Save text).
    public bool Edited => Original == null || TakeOut || !_bytes.AsSpan().SequenceEqual(Original);

    /// A line only the text layer has, marked to come out of it at the next Save text ("Take out of the text layer",
    /// pending like any edit: Undo takes the mark back). A line with text under it is taken out by reading as that
    /// text again, an ordinary edit, and is never marked.
    public bool TakeOut { get; internal set; }

    public string Markup => _markup ??= MsbtMarkup.ToMarkup(_bytes);
    /// The words only; pages are separated by <see cref="MsbtMarkup.PageBreak"/>.
    public string PlainText => _plain ??= MsbtMarkup.PlainText(_bytes);
    /// One line of at most ~80 characters for lists.
    public string Preview => _preview ??= MsbtMarkup.Preview(PlainText);
    public List<string> Pages => MsbtMarkup.Pages(_bytes);

    /// "EventFlowMsg/Npc_Hylia_Malon_Adult:Talk_09", the form event flows use.
    public string Reference => DialogueStore.Reference(File, Label);

    public override string ToString() => Reference;
}

/// One language's message archive (Mals/&lt;Lang&gt;.Product.&lt;ver&gt;.sarc.zs: a SARC of MSBT files), read from the mod's
/// copy when the mod has one, else from the game. Files are parsed when first asked for. Edits are staged in memory
/// (changed texts, new labels) and written to the mod with <see cref="Write"/>.
public sealed class DialogueStore
{
    public const string Folder = "Mals/";
    public const string DefaultLanguage = "USen";
    static readonly Regex ArchiveName = new(@"^Mals/([A-Za-z]+)\.Product\.(\d+)\.sarc\.zs$", RegexOptions.Compiled | RegexOptions.CultureInvariant);

    readonly object _lock = new();
    readonly Dictionary<string, byte[]> _members;
    /// The game's own members when the archive was read from a mod (to tell which lines the mod changed); null:
    /// the members are the game's.
    readonly Dictionary<string, byte[]>? _game;
    readonly Dictionary<string, List<DialogueLine>> _parsed = new(StringComparer.Ordinal);
    readonly Dictionary<string, Dictionary<string, DialogueLine>> _byLabel = new(StringComparer.Ordinal);
    readonly HashSet<DialogueLine> _touched = [];
    List<DialogueLine>? _all;
    /// Who supplies a changed line (file, label, bytes); null: not known (see <see cref="DialogueLine.Origin"/>).
    Func<string, string, byte[], LineOrigin?>? _originOf;

    /// The archive the store was read from, unpacked (null for a store made from loose members): what a write of the
    /// staged edits goes onto when the archive was read from the mod written to.
    internal byte[]? LoadedPlain { get; private set; }

    /// Why the game's own text could not be read beside a mod's (null: it was, or the store is the game's): every
    /// line then reads as if the mod's text were the game's.
    public string? GameProblem { get; private set; }

    public string Language { get; }
    /// "Mals/USen.Product.110.sarc.zs"
    public string RomfsPath { get; }
    /// True when the archive was read from the mod's own copy.
    public bool FromMod { get; private set; }
    /// The member names (…/….msbt), sorted.
    public IReadOnlyList<string> Files { get; }
    /// Files that could not be read (name -> why); they have no lines.
    public Dictionary<string, string> Problems { get; } = new(StringComparer.Ordinal);

    DialogueStore(string language, string romfsPath, Dictionary<string, byte[]> members, Dictionary<string, byte[]>? game = null)
    {
        Language = language; RomfsPath = romfsPath; _members = members; _game = game;
        Files = members.Keys.Where(k => k.EndsWith(".msbt", StringComparison.OrdinalIgnoreCase)).OrderBy(k => k, StringComparer.Ordinal).ToList();
    }

    // ------------------------------------------------------------------ where the archives are

    /// Language code -> the romfs path of its newest archive.
    public static SortedDictionary<string, string> Archives(Studio studio) =>
        ArchivesOf(studio.Vanilla ?? throw new InvalidOperationException("The game dump is needed (set it in Settings)."));

    /// The language codes the game has ("USen", "EUfr", "JPja", …).
    public static List<string> Languages(Studio studio) => [.. Archives(studio).Keys];

    /// Language code -> the romfs path of its newest archive, from a game dump (see <see cref="Archives"/>).
    public static SortedDictionary<string, string> ArchivesOf(VanillaStore van)
    {
        var best = new SortedDictionary<string, (int Ver, string Path)>(StringComparer.Ordinal);
        foreach (var p in van.Paths)
        {
            if (!p.StartsWith(Folder, StringComparison.Ordinal)) continue;
            var m = ArchiveName.Match(p);
            if (!m.Success || !int.TryParse(m.Groups[2].Value, out int ver)) continue;
            if (!best.TryGetValue(m.Groups[1].Value, out var cur) || ver > cur.Ver) best[m.Groups[1].Value] = (ver, p);
        }
        var res = new SortedDictionary<string, string>(StringComparer.Ordinal);
        foreach (var (k, v) in best) res[k] = v.Path;
        return res;
    }

    /// 110 for "Mals/USen.Product.110.sarc.zs"; null for any other path.
    public static int? ArchiveVersion(string romfsPath) =>
        ArchiveName.Match(romfsPath) is { Success: true } m && int.TryParse(m.Groups[2].Value, out int v) ? v : null;

    /// The language of a message archive path ("USen"); null for any other path.
    public static string? ArchiveLanguage(string romfsPath) => ArchiveName.Match(romfsPath) is { Success: true } m ? m.Groups[1].Value : null;

    public static string ArchivePath(Studio studio, string language) =>
        Archives(studio).TryGetValue(language, out var p) ? p
        : throw new ArgumentException($"The game has no {language} messages. Languages: {string.Join(", ", Languages(studio))}");

    static string ModFile(string modRoot, string romfs) => Path.Combine(modRoot, "romfs", romfs.Replace('/', Path.DirectorySeparatorChar));

    /// The decompressed archive: the mod's copy when it has one, else the game's.
    static byte[] ReadArchive(Studio studio, string romfs, string? modRoot, out bool fromMod)
    {
        fromMod = false;
        if (!string.IsNullOrEmpty(modRoot) && ModArchive(studio.Game, modRoot, romfs) is { } mine) { fromMod = true; return mine; }
        var raw = studio.Vanilla?.Read(romfs) ?? throw new FileNotFoundException(romfs);
        return Restbl.GameData.IsZstd(raw) ? studio.Game.Decompress(raw, romfs) : raw;
    }

    // ------------------------------------------------------------------ a mod's archives, unpacked once per change

    sealed record ModCopy(long Length, long Ticks, byte[] Plain);
    static readonly Dictionary<string, ModCopy> ModCopies = new(StringComparer.OrdinalIgnoreCase);
    static int _keepModCopies;

    /// How many times a mod's message archive was read and unpacked (not answered from a kept copy): for tests.
    internal static int ModUnpacks;

    /// While held, every mod message archive that is unpacked is kept (by its file's size and time), so the steps
    /// of one change that each read the mod's copy (a swap: the name plates, then the text pass; DLG-P1) unpack it
    /// once. A write through <see cref="NoteWritten"/> keeps the bytes written, so the next step reads none.
    /// Dispose to let go: the kept copies are dropped when the last holder does. Never change the bytes it gives.
    public static IDisposable KeepModArchives()
    {
        lock (ModCopies) _keepModCopies++;
        return new KeptModArchives();
    }

    sealed class KeptModArchives : IDisposable
    {
        int _done;
        public void Dispose()
        {
            if (Interlocked.Exchange(ref _done, 1) != 0) return;
            lock (ModCopies) if (--_keepModCopies <= 0) { _keepModCopies = 0; ModCopies.Clear(); }
        }
    }

    /// The mod's own copy of an archive, unpacked; null when the mod has none. Shared while
    /// <see cref="KeepModArchives"/> is held: never change it.
    internal static byte[]? ModArchive(Restbl.GameData game, string modRoot, string romfs)
    {
        string f = ModFile(modRoot, romfs);
        var fi = new FileInfo(f);
        if (!fi.Exists) return null;
        string key = fi.FullName;
        lock (ModCopies)
            if (_keepModCopies > 0 && ModCopies.TryGetValue(key, out var have) && have.Length == fi.Length && have.Ticks == fi.LastWriteTimeUtc.Ticks) return have.Plain;
        Interlocked.Increment(ref ModUnpacks);
        var raw = File.ReadAllBytes(f);
        var plain = Restbl.GameData.IsZstd(raw) ? game.Decompress(raw, romfs) : raw;
        lock (ModCopies)
            if (_keepModCopies > 0) ModCopies[key] = new ModCopy(fi.Length, fi.LastWriteTimeUtc.Ticks, plain);
        return plain;
    }

    /// A mod's archive was just written from these unpacked bytes: while <see cref="KeepModArchives"/> is held the
    /// next reader of that file gets them without unpacking it again.
    internal static void NoteWritten(string file, byte[] plain)
    {
        lock (ModCopies)
        {
            if (_keepModCopies <= 0) return;
            try
            {
                var fi = new FileInfo(file);
                if (fi.Exists) ModCopies[fi.FullName] = new ModCopy(fi.Length, fi.LastWriteTimeUtc.Ticks, plain);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException) { }
        }
    }

    public static DialogueStore Load(Studio studio, string language = DefaultLanguage, string? modRoot = null)
    {
        string romfs = ArchivePath(studio, language);
        if (string.IsNullOrEmpty(modRoot) || !File.Exists(ModFile(modRoot, romfs)))
        {
            // the game's own: read once per dump and language (DLG-P1), each store with its own copy of the member list
            var (gamePlain, members) = GameArchive(studio, romfs);
            return new DialogueStore(language, romfs, new Dictionary<string, byte[]>(members, StringComparer.Ordinal)) { LoadedPlain = gamePlain };
        }
        var plain = ReadArchive(studio, romfs, modRoot, out bool fromMod);
        // read from a mod: the game's archive too, so the lines the mod changed can be told apart
        Dictionary<string, byte[]>? game = null;
        string? problem = null;
        try { game = GameMembers(studio, romfs); }
        catch (Exception e) when (e is IOException or InvalidDataException or InvalidOperationException) { problem = e.Message; }
        var store = new DialogueStore(language, romfs, GameSarc.Read(plain), game) { FromMod = fromMod, LoadedPlain = plain, GameProblem = problem };
        // the mod's lines: the ones its player swap wrote are the dialogue swap's (DLG-UI2), the rest the mod's own
        string name = Path.GetFileName(Path.GetFullPath(modRoot).TrimEnd('\\', '/'));
        var record = SwapTextRecord.Read(modRoot);
        var swap = new LineOrigin(TextContributor.DialogueSwap, name);
        var own = new LineOrigin(TextContributor.Mod, name);
        store._originOf = record.Existed ? (f, l, b) => record.Wrote(language, f, l, b) ? swap : own : (_, _, _) => own;
        return store;
    }

    /// A store over the game's own archive, already unpacked (<see cref="GameArchive(Studio, string)"/>): its own
    /// copy of the member list.
    internal static DialogueStore FromGame(string language, string romfs, byte[] plain, Dictionary<string, byte[]> members) =>
        new(language, romfs, new Dictionary<string, byte[]>(members, StringComparer.Ordinal)) { LoadedPlain = plain };

    /// One language's text as the next install leaves it (<see cref="GameText.Resolve"/>): the resolved archive, the
    /// game's members to tell the changed lines by, and who supplies each changed line.
    internal static DialogueStore FromResolved(string language, string romfs, byte[] plain, Dictionary<string, byte[]> gameMembers, Func<string, string, byte[], LineOrigin?> originOf) =>
        new(language, romfs, GameSarc.Read(plain), gameMembers) { FromMod = true, LoadedPlain = plain, _originOf = originOf };

    // ------------------------------------------------------------------ the game's own archives, read once

    sealed record GameCopy(string Key, byte[] Plain, Dictionary<string, byte[]> Members);
    static readonly List<GameCopy> GameCopies = [];
    const int GameCopiesKept = 4;

    /// The game's own archive (unpacked) and its members, read once per game dump and path and shared by every
    /// store, the swap's text pass and the install's text checks. Never change what it returns: copy the member list.
    internal static (byte[] Plain, Dictionary<string, byte[]> Members) GameArchive(Studio studio, string romfs) =>
        GameArchive(studio.Game, studio.Vanilla ?? throw new FileNotFoundException(romfs), romfs);

    /// How many times the game's own archive was read and unpacked (not answered from the kept copy): for tests.
    internal static int GameUnpacks;

    /// <see cref="GameArchive(Studio, string)"/> for the install, which has the game data and the dump but no Studio
    /// (the same kept copies: the dump is identified the way <see cref="Studio.DumpKey"/> does).
    internal static (byte[] Plain, Dictionary<string, byte[]> Members) GameArchive(Restbl.GameData game, VanillaStore vanilla, string romfs)
    {
        string dump = $"{vanilla.Description}|{vanilla.Count}";
        string key = dump + "|" + romfs;
        lock (GameCopies)
        {
            int i = GameCopies.FindIndex(c => c.Key == key);
            if (i >= 0) { var hit = GameCopies[i]; GameCopies.RemoveAt(i); GameCopies.Add(hit); return (hit.Plain, hit.Members); }
        }
        Interlocked.Increment(ref GameUnpacks);
        var raw = vanilla.Read(romfs) ?? throw new FileNotFoundException(romfs);
        var plain = Restbl.GameData.IsZstd(raw) ? game.Decompress(raw, romfs) : raw;
        var members = GameSarc.Read(plain);
        lock (GameCopies)
        {
            GameCopies.RemoveAll(c => c.Key == key || !c.Key.StartsWith(dump + "|", StringComparison.Ordinal));
            GameCopies.Add(new GameCopy(key, plain, members));
            while (GameCopies.Count > GameCopiesKept) GameCopies.RemoveAt(0);
        }
        return (plain, members);
    }

    /// The game's own members of an archive (shared: never change it).
    internal static Dictionary<string, byte[]> GameMembers(Studio studio, string romfs) => GameArchive(studio, romfs).Members;

    /// A store over loose message files (member name -> MSBT bytes). <paramref name="gameMembers"/>: the game's
    /// own files when <paramref name="members"/> are a mod's (null: they are the game's).
    public static DialogueStore FromMembers(string language, string romfsPath, IDictionary<string, byte[]> members, IDictionary<string, byte[]>? gameMembers = null) =>
        new(language, romfsPath, new Dictionary<string, byte[]>(members, StringComparer.Ordinal), gameMembers == null ? null : new Dictionary<string, byte[]>(gameMembers, StringComparer.Ordinal));

    // ------------------------------------------------------------------ files and lines

    /// "EventFlowMsg/X" or "EventFlowMsg/X.msbt" -> the member name.
    public static string FileName(string file) => file.EndsWith(".msbt", StringComparison.OrdinalIgnoreCase) ? file : file + ".msbt";

    /// "EventFlowMsg/X.msbt", "Talk_01" -> "EventFlowMsg/X:Talk_01".
    public static string Reference(string file, string label) =>
        (file.EndsWith(".msbt", StringComparison.OrdinalIgnoreCase) ? file[..^5] : file) + ":" + label;

    /// The message file a character's own lines are in.
    public static string CharacterFile(string character) => "EventFlowMsg/" + character + ".msbt";

    public bool HasFile(string file) => _members.ContainsKey(FileName(file));

    /// The file's original bytes as loaded (or as last written).
    internal byte[]? FileBytes(string file) => _members.GetValueOrDefault(FileName(file));

    /// The lines of a file in the file's own order (added lines last). Unknown file: empty.
    public IReadOnlyList<DialogueLine> Lines(string file)
    {
        file = FileName(file);
        lock (_lock)
        {
            if (_parsed.TryGetValue(file, out var have)) return have;
            var list = new List<DialogueLine>();
            if (_members.TryGetValue(file, out var data))
            {
                try
                {
                    int n = 0;
                    foreach (var e in MsbtFile.Parse(data).Entries()) list.Add(new DialogueLine(file, e.Label, e.Bytes, e.Bytes, n++) { Game = e.Bytes });
                    if (_game != null && !(_game.TryGetValue(file, out var gameData) && gameData.AsSpan().SequenceEqual(data)))
                    {
                        // the mod's file differs from the game's (or the game has none): compare line by line
                        var theirs = new Dictionary<string, byte[]>(StringComparer.Ordinal);
                        if (gameData != null)
                            try { foreach (var e in MsbtFile.Parse(gameData).Entries()) theirs.TryAdd(e.Label, e.Bytes); }
                            catch (Exception ex) when (ex is InvalidDataException or NotSupportedException or IndexOutOfRangeException or ArgumentException or OverflowException) { }
                        foreach (var l in list) l.Game = theirs.GetValueOrDefault(l.Label);
                        if (_originOf != null)
                            foreach (var l in list)
                                if (l.Altered) l.Origin = _originOf(file, l.Label, l.Bytes);
                    }
                }
                catch (Exception ex) when (ex is InvalidDataException or NotSupportedException or IndexOutOfRangeException or ArgumentException or OverflowException)
                {
                    Problems[file] = ex.Message;
                }
            }
            _parsed[file] = list;
            var map = new Dictionary<string, DialogueLine>(list.Count, StringComparer.Ordinal);
            foreach (var l in list) map.TryAdd(l.Label, l);
            _byLabel[file] = map;
            return list;
        }
    }

    /// Every line of every file (file order, then the file's own order). Parses everything on first use.
    public IReadOnlyList<DialogueLine> AllLines()
    {
        lock (_lock)
        {
            if (_all != null) return _all;
            var all = new List<DialogueLine>(16384);
            foreach (var f in Files) all.AddRange(Lines(f));
            return _all = all;
        }
    }

    public DialogueLine? Find(string file, string label)
    {
        file = FileName(file);
        Lines(file);
        lock (_lock) return _byLabel.TryGetValue(file, out var m) ? m.GetValueOrDefault(label) : null;
    }

    /// Lines whose words, label or file name contain the text (case-insensitive; several words must all match).
    /// <paramref name="within"/>: only these lines (default: every file).
    public List<DialogueLine> Search(string text, IEnumerable<DialogueLine>? within = null)
    {
        IEnumerable<DialogueLine> src;
        if (within != null) src = within;
        else lock (_lock) src = AllLines().ToArray();
        var words = (text ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (words.Length == 0) return [.. src];
        var res = new List<DialogueLine>();
        foreach (var l in src) if (Matches(l, words)) res.Add(l);
        return res;
    }

    public static bool Matches(DialogueLine l, string[] words)
    {
        foreach (var w in words)
            if (l.PlainText.IndexOf(w, StringComparison.OrdinalIgnoreCase) < 0 && l.Label.IndexOf(w, StringComparison.OrdinalIgnoreCase) < 0
                && l.File.IndexOf(w, StringComparison.OrdinalIgnoreCase) < 0) return false;
        return true;
    }

    // ------------------------------------------------------------------ staged edits

    /// Raised after the set of staged edits changed (on the thread that made the change).
    public event Action? Changed;

    /// Lines that differ from the archive: changed texts and added labels.
    public List<DialogueLine> Edited { get { lock (_lock) return _touched.Where(l => l.Edited).OrderBy(l => l.File, StringComparer.Ordinal).ThenBy(l => l.Order).ToList(); } }

    public bool Dirty { get { lock (_lock) return _touched.Any(l => l.Edited); } }

    /// Stages a new text for the line. Throws <see cref="MarkupException"/> (a FormatException) when the markup is
    /// malformed; nothing changes then.
    public void SetMarkup(DialogueLine line, string markup) => SetBytes(line, MsbtMarkup.FromMarkup(markup));

    public void SetBytes(DialogueLine line, byte[] bytes)
    {
        lock (_lock)
        {
            if (!_byLabel.TryGetValue(line.File, out var m) || !ReferenceEquals(m.GetValueOrDefault(line.Label), line))
                throw new ArgumentException($"{line} is not a line of this store.");
            line.Bytes = bytes;
            line.TakeOut = false;     // given a text: it stays (an undo of "Take out of the text layer")
            if (line.Edited) _touched.Add(line); else _touched.Remove(line);
        }
        Changed?.Invoke();
    }

    /// null when the label can be added to the file, otherwise what is wrong with it.
    public string? LabelProblem(string file, string label)
    {
        file = FileName(file);
        if (!HasFile(file)) return $"There is no message file {file}; new message files can't be added, only lines in existing ones.";
        if (Problems.TryGetValue(file, out var why)) return $"{file} could not be read: {why}";
        if (AddProblem(file) is { } fixedLines) return fixedLines;
        if (MsbtFile.LabelProblem(label) is { } p) return p;
        return Find(file, label) != null ? $"{file[..^5]} already has a line called {label}." : null;
    }

    readonly Dictionary<string, string?> _addProblems = new(StringComparer.Ordinal);

    /// Why no line can be added to that message file (null: one can): it has a section with one record per text
    /// (<see cref="MsbtFile.PerTextSection"/>), which this app keeps as it is, so a new line can't be installed
    /// (TXT-B5). Asked at New line… and at Save, so the user hears it then and not as a dropped line at install.
    public string? AddProblem(string file)
    {
        file = FileName(file);
        lock (_lock)
        {
            if (_addProblems.TryGetValue(file, out var known)) return known;
            string? why = null;
            try
            {
                if (_members.TryGetValue(file, out var data) && MsbtFile.Parse(data).PerTextSection is { } section)
                    why = $"{file[..^5]} keeps one {section} record per line, so new lines can't be added to it (its lines can still be changed).";
            }
            catch (Exception e) when (e is InvalidDataException or NotSupportedException) { }
            return _addProblems[file] = why;
        }
    }

    /// Stages a new line at the end of the file.
    public DialogueLine Add(string file, string label, string markup = "")
    {
        file = FileName(file);
        var bytes = MsbtMarkup.FromMarkup(markup);
        if (LabelProblem(file, label) is { } p) throw new ArgumentException(p);
        DialogueLine line;
        lock (_lock)
        {
            var list = (List<DialogueLine>)Lines(file);
            line = new DialogueLine(file, label, bytes, null, list.Count == 0 ? 0 : list[^1].Order + 1);
            list.Add(line);
            _byLabel[file][label] = line;
            _touched.Add(line);
            _all = null;
        }
        Changed?.Invoke();
        return line;
    }

    static readonly Regex Numbered = new(@"^(.*?)(\d+)$", RegexOptions.Compiled | RegexOptions.CultureInvariant);

    /// The next free label following the file's pattern: after "Talk_57" comes "Talk_58" (same digits width).
    /// <paramref name="like"/>: a label whose series to continue; default: the file's most common numbered family.
    /// Files keep separate runs in one family (Talk_00…61, Talk_100…107, Talk_900…904): the run that holds
    /// <paramref name="like"/> (default: the lowest run) is the one continued, so the answer is Talk_62, not Talk_905.
    public string NextLabel(string file, string? like = null)
    {
        var lines = Lines(file);
        string? prefix = null; int width = 2; long from = -1;
        if (like != null && Numbered.Match(like) is { Success: true } lm && long.TryParse(lm.Groups[2].Value, out long ln))
        {
            prefix = lm.Groups[1].Value; width = lm.Groups[2].Length; from = ln;
        }
        if (prefix == null)
        {
            var fam = lines.Select(l => Numbered.Match(l.Label)).Where(m => m.Success)
                           .GroupBy(m => m.Groups[1].Value, StringComparer.Ordinal).OrderByDescending(g => g.Count()).FirstOrDefault();
            if (fam != null) { prefix = fam.Key; width = fam.Min(m => m.Groups[2].Length); }
            else prefix = "Talk_";
        }
        var numbers = new SortedSet<long>();
        foreach (var l in lines)
        {
            var m = Numbered.Match(l.Label);
            if (m.Success && m.Groups[1].Value == prefix && long.TryParse(m.Groups[2].Value, out long n)) numbers.Add(n);
        }
        long last = -1;
        if (numbers.Count > 0)
        {
            last = from >= 0 && numbers.Contains(from) ? from : numbers.Min;
            foreach (long n in numbers.GetViewBetween(last, long.MaxValue))
            {
                if (n - last > 10) break;      // a gap: the next run starts here
                last = n;
            }
        }
        for (long n = last + 1; ; n++)
        {
            string name = prefix + n.ToString(new string('0', Math.Max(1, width)));
            if (Find(file, name) == null) return name;
        }
    }

    /// Takes the staged change back: an edited line gets its text back, an added line is removed.
    public void Revert(DialogueLine line)
    {
        lock (_lock)
        {
            if (!_byLabel.TryGetValue(line.File, out var m) || !ReferenceEquals(m.GetValueOrDefault(line.Label), line)) return;
            if (line.Original == null)
            {
                _parsed[line.File].Remove(line);
                m.Remove(line.Label);
                _all = null;
            }
            else line.Bytes = line.Original;
            line.TakeOut = false;
            _touched.Remove(line);
        }
        Changed?.Invoke();
    }

    /// Marks a line only the text layer has to come out of it at the next Save text (a pending edit; see
    /// <see cref="DialogueLine.TakeOut"/>). Throws for a line that is not of this store.
    internal void MarkTakeOut(DialogueLine line)
    {
        lock (_lock)
        {
            if (!_byLabel.TryGetValue(line.File, out var m) || !ReferenceEquals(m.GetValueOrDefault(line.Label), line))
                throw new ArgumentException($"{line} is not a line of this store.");
            line.TakeOut = true;
            _touched.Add(line);
        }
        Changed?.Invoke();
    }

    // ------------------------------------------------------------------ writing

    /// The member with the staged edits of <paramref name="lines"/> applied (changed labels set, new labels added).
    public static byte[] ApplyTo(byte[] msbt, IEnumerable<DialogueLine> lines)
    {
        var f = MsbtFile.Parse(msbt);
        foreach (var l in lines)
            if (f.Contains(l.Label)) f.Set(l.Label, l.Bytes); else f.Add(l.Label, l.Bytes);
        return f.Write();
    }

    /// The archive with the staged edits applied: only the edited members are replaced. <paramref name="members"/>
    /// receives the new bytes of each replaced member.
    public byte[] BuildArchive(byte[] plainSarc, out Dictionary<string, byte[]> members)
    {
        members = new Dictionary<string, byte[]>(StringComparer.Ordinal);
        var sarc = GameSarc.Open(plainSarc);
        foreach (var g in Edited.GroupBy(l => l.File, StringComparer.Ordinal))
        {
            int i = sarc.Entries.FindIndex(e => e.Name == g.Key);
            if (i < 0) throw new InvalidOperationException($"The archive has no {g.Key}.");
            var data = ApplyTo(sarc.Entries[i].Data, g);
            sarc.Entries[i] = sarc.Entries[i] with { Data = data };
            members[g.Key] = data;
        }
        return sarc.Write();
    }

    /// What <see cref="Write"/> did.
    public sealed record Written(string File, string? Backup, string RomfsPath, IReadOnlyList<string> Members, int Lines, int Added)
    {
        /// "Wrote" (into a mod), "Saved" (into the text layer).
        public string Verb { get; init; } = "Wrote";
        public string Summary =>
            $"{Verb} {Lines} line{(Lines == 1 ? "" : "s")}{(Added > 0 ? $" ({Added} new)" : "")} in {Members.Count} message file{(Members.Count == 1 ? "" : "s")} {(Verb == "Wrote" ? "to" : "of")} {RomfsPath}"
            + (Backup != null ? " (previous copy backed up)" : "");
    }

    /// Writes the staged edits into the mod: its copy of the language archive (Mals/&lt;Lang&gt;.Product.&lt;ver&gt;.sarc.zs) = that mod's current
    /// copy (else the game's) with the edited lines put in, packed with the game dictionary. It goes through
    /// <see cref="ModWrites"/>: the mod's previous copy is backed up and the write is announced. Afterwards the
    /// written lines are the store's baseline. When the mod is not the one the store's text came from, the store's
    /// other lines still read as that other text: the caller loads the store again from the mod written to.
    /// null: nothing to write.
    public Written? Write(Studio studio, string modRoot)
    {
        var edited = Edited;
        if (edited.Count == 0) return null;
        ModWrite w;
        Dictionary<string, byte[]> members;
        // one writer of the mod's copy at a time (a swap's text pass may be writing it on another thread: DLG-B3)
        using (GameText.Hold(modRoot, RomfsPath))
        {
            var plain = ReadArchive(studio, RomfsPath, modRoot, out _);
            var outPlain = BuildArchive(plain, out members);
            w = ModWrites.Write(studio, ModWrites.For(studio, modRoot), RomfsPath, outPlain);
            NoteWritten(w.File, outPlain);
        }
        int added = edited.Count(l => l.Added);
        Commit(edited, members);
        FromMod = true;
        return new Written(w.File, w.Backup, RomfsPath, [.. members.Keys.OrderBy(k => k, StringComparer.Ordinal)], edited.Count, added);
    }

    /// Makes the current texts of these lines the baseline (they were written).
    void Commit(List<DialogueLine> written, Dictionary<string, byte[]> members)
    {
        lock (_lock)
        {
            foreach (var (k, v) in members) _members[k] = v;
            foreach (var l in written) { l.Original = l.Bytes; l.Beneath = l.Bytes; l.Layered = false; _touched.Remove(l); }
        }
        Changed?.Invoke();
    }

    // ------------------------------------------------------------------ the text layer

    /// Puts a line of the text layer on the store as its loaded text (not as an edit): the line keeps the text
    /// under it (<see cref="DialogueLine.Beneath"/>). A label the file lacks is added as a line of the layer. False
    /// when the store has no such message file.
    internal bool PutLayer(string file, string label, byte[] bytes)
    {
        file = FileName(file);
        if (!HasFile(file)) return false;
        lock (_lock)
        {
            var list = (List<DialogueLine>)Lines(file);
            var map = _byLabel[file];
            if (map.TryGetValue(label, out var line))
            {
                line.Bytes = bytes; line.Original = bytes; line.Layered = true;
                _touched.Remove(line);
            }
            else
            {
                line = new DialogueLine(file, label, bytes, bytes, list.Count == 0 ? 0 : list[^1].Order + 1) { Beneath = null, Layered = true };
                list.Add(line);
                map[label] = line;
                _all = null;
            }
        }
        return true;
    }

    /// The lines were saved into the text layer: their text is the baseline now, and a line that reads as the text
    /// under it again is no longer the layer's.
    internal void CommitLayer(IEnumerable<DialogueLine> saved)
    {
        lock (_lock)
            foreach (var l in saved)
            {
                if (l.TakeOut)
                {
                    // taken out of the layer: a line only the layer had goes
                    if (_byLabel.TryGetValue(l.File, out var m) && ReferenceEquals(m.GetValueOrDefault(l.Label), l)) { _parsed[l.File].Remove(l); m.Remove(l.Label); _all = null; }
                    l.TakeOut = false; l.Layered = false;
                    _touched.Remove(l);
                    continue;
                }
                l.Original = l.Bytes;
                l.Layered = l.Beneath == null || !l.Bytes.AsSpan().SequenceEqual(l.Beneath);
                _touched.Remove(l);
            }
        Changed?.Invoke();
    }

    /// The line was taken out of the text layer: it reads as the text under it again (a line only the layer had
    /// goes). Unsaved edits of it are dropped too.
    internal void Unlayer(DialogueLine line)
    {
        lock (_lock)
        {
            if (!_byLabel.TryGetValue(line.File, out var m) || !ReferenceEquals(m.GetValueOrDefault(line.Label), line)) return;
            if (line.Beneath == null)
            {
                _parsed[line.File].Remove(line);
                m.Remove(line.Label);
                _all = null;
            }
            else { line.Bytes = line.Beneath; line.Original = line.Beneath; }
            line.Layered = false;
            _touched.Remove(line);
        }
        Changed?.Invoke();
    }
}
