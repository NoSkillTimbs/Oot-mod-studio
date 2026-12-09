using System.Text.Json;

namespace OotModStudio.Dialogue;

/// What the player swap's text pass wrote into a mod (1.5.3, DLG-C3/C4): &lt;mod&gt;\.dialogue-swap.json, one entry per
/// line, by language, message file and label, with a hash of the bytes the pass left there (<see cref="PlayerText.Hash"/>).
/// It sits beside .imports.json and .equipment-offsets.json, outside romfs, so it is never installed.
///
/// Two readers:
/// - the next pass (<see cref="Import.Swap.SwapText"/>): a line is the pass's own only while its bytes still hash to
///   what the pass wrote. A line the user changed afterwards (even back to the game's words, "Dark Link") is the
///   user's and is kept; older swap text stays the pass's even when the map or the game no longer explain it.
/// - the game text merge at install (<see cref="GameText"/>): those lines are the dialogue swap's, which wins over
///   other mods' changes to the same lines (the rule: text layer › dialogue swap › mods by load order).
///
/// A mod without the file (swapped before 1.5.3) falls back to the older rule: a line is the pass's when it reads as
/// the game has it or as a pass would have written it for some character.
public sealed class SwapTextRecord
{
    public const string FileName = ".dialogue-swap.json";
    public const int FormatVersion = 1;

    sealed class Shape
    {
        public int Version { get; set; } = FormatVersion;
        /// language -> "EventFlowMsg/X.msbt:Label" -> hash (8 hex digits)
        public SortedDictionary<string, SortedDictionary<string, string>> Lines { get; set; } = new(StringComparer.Ordinal);
    }

    static readonly JsonSerializerOptions Json = new() { WriteIndented = true };

    readonly SortedDictionary<string, SortedDictionary<string, uint>> _lines = new(StringComparer.Ordinal);

    /// The mod folder (null: in memory only).
    public string? ModRoot { get; }
    /// The mod had a record when it was read (false: swapped before 1.5.3, or never by the pass).
    public bool Existed { get; private set; }

    SwapTextRecord(string? modRoot) { ModRoot = modRoot; }

    public static string PathOf(string modRoot) => Path.Combine(modRoot, FileName);

    /// Size and time of the record ("" when there is none): for cache keys that must change when it does.
    public static string StampOf(string? modRoot)
    {
        if (string.IsNullOrWhiteSpace(modRoot)) return "";
        try
        {
            var fi = new FileInfo(PathOf(modRoot));
            return fi.Exists ? $"{fi.Length}*{fi.LastWriteTimeUtc.Ticks}" : "";
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException) { return "?"; }
    }

    /// The mod's record; empty (and <see cref="Existed"/> false) when it has none or it can't be read.
    public static SwapTextRecord Read(string? modRoot)
    {
        var r = new SwapTextRecord(modRoot);
        if (string.IsNullOrWhiteSpace(modRoot)) return r;
        try
        {
            string f = PathOf(modRoot);
            if (!File.Exists(f)) return r;
            var shape = JsonSerializer.Deserialize<Shape>(File.ReadAllText(f));
            if (shape?.Lines == null) return r;
            foreach (var (lang, lines) in shape.Lines)
            {
                var into = r.Language(lang);
                foreach (var (key, hex) in lines)
                    if (uint.TryParse(hex, System.Globalization.NumberStyles.HexNumber, System.Globalization.CultureInfo.InvariantCulture, out uint h)) into[key] = h;
            }
            r.Existed = true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or NotSupportedException or ArgumentException) { }
        return r;
    }

    public static SwapTextRecord InMemory() => new(null);

    static string Key(string file, string label) => DialogueStore.FileName(file) + ":" + label;

    SortedDictionary<string, uint> Language(string language)
    {
        if (!_lines.TryGetValue(language, out var l)) _lines[language] = l = new SortedDictionary<string, uint>(StringComparer.Ordinal);
        return l;
    }

    public bool IsEmpty => _lines.Values.All(l => l.Count == 0);

    /// How many lines the record holds in a language.
    public int Count(string language) => _lines.TryGetValue(language, out var l) ? l.Count : 0;

    /// The hash the pass left for a line; null when the record has no entry for it.
    public uint? HashOf(string language, string file, string label) =>
        _lines.TryGetValue(language, out var l) && l.TryGetValue(Key(file, label), out uint h) ? h : null;

    /// The line's bytes are what the pass wrote there.
    public bool Wrote(string language, string file, string label, ReadOnlySpan<byte> bytes) =>
        HashOf(language, file, label) is uint h && h == PlayerText.Hash(bytes);

    /// The pass left these bytes on the line.
    public void Set(string language, string file, string label, ReadOnlySpan<byte> bytes) => Language(language)[Key(file, label)] = PlayerText.Hash(bytes);

    /// The line is not the pass's (the user's own now).
    public void Remove(string language, string file, string label)
    {
        if (_lines.TryGetValue(language, out var l)) l.Remove(Key(file, label));
    }

    /// Writes the record into the mod (an empty one removes the file). Nothing for an in-memory record.
    public void Save()
    {
        if (ModRoot == null) return;
        string f = PathOf(ModRoot);
        if (IsEmpty)
        {
            if (File.Exists(f)) File.Delete(f);
            return;
        }
        var shape = new Shape();
        foreach (var (lang, lines) in _lines)
        {
            if (lines.Count == 0) continue;
            var o = new SortedDictionary<string, string>(StringComparer.Ordinal);
            foreach (var (k, h) in lines) o[k] = h.ToString("X8", System.Globalization.CultureInfo.InvariantCulture);
            shape.Lines[lang] = o;
        }
        Directory.CreateDirectory(ModRoot);
        string tmp = f + ".writing";
        File.WriteAllText(tmp, JsonSerializer.Serialize(shape, Json));
        File.Move(tmp, f, overwrite: true);
        Existed = true;
    }
}
