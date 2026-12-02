using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using OotModStudio.Restbl;
using OotModStudio.Workspace;

namespace OotModStudio.Models;

/// What the Models list's background check found for each file of a model source, kept on disk between sessions:
/// a file whose size and time are unchanged is not read again. One file per source under
/// %LOCALAPPDATA%\OotModStudio\model-reports, for one set of game data (another data folder or game version starts
/// it again). The check of a 7,893-file source took 31–45 s of every core at every start; with this it only reads
/// what changed, and only when Files › Models is opened.
public sealed class ModelReportCache
{
    public const int Schema = 1;

    /// One file's result (the list's columns; the details box reads the file again for the rest).
    public sealed record Row(long Size, long Ticks, VanillaState? State, uint? Vanilla, uint? Required, uint Dictionary, int Plain, string? Error);

    sealed record Stored(int Schema, string Source, string Game, Dictionary<string, Row> Rows);

    static readonly JsonSerializerOptions Json = new() { DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull, Converters = { new JsonStringEnumConverter() } };

    readonly ConcurrentDictionary<string, Row> _rows;
    int _changes;

    public string File { get; }
    public string Source { get; }
    public string Game { get; }

    /// Results kept for this source and game data that are still current.
    public int Count => _rows.Count;

    ModelReportCache(string file, string source, string game, Dictionary<string, Row>? rows)
    {
        File = file; Source = source; Game = game;
        _rows = new ConcurrentDictionary<string, Row>(rows ?? [], StringComparer.Ordinal);
    }

    /// The default folder.
    public static string DefaultFolder => Path.Combine(AppPaths.Local, "model-reports");

    /// The kept results of <paramref name="source"/> (its description: a folder or a .nup) for the game data
    /// <paramref name="game"/> identifies (data folder and version); empty when none are kept or they were for other data.
    public static ModelReportCache Open(string source, string game, string? folder = null)
    {
        string name = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(source.ToLowerInvariant())))[..16].ToLowerInvariant();
        string file = Path.Combine(folder ?? DefaultFolder, $"reports_{name}.json");
        Dictionary<string, Row>? rows = null;
        try
        {
            if (System.IO.File.Exists(file))
            {
                using var fs = System.IO.File.OpenRead(file);
                var s = JsonSerializer.Deserialize<Stored>(fs, Json);
                if (s != null && s.Schema == Schema && s.Game == game && string.Equals(s.Source, source, StringComparison.OrdinalIgnoreCase)) rows = s.Rows;
            }
        }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException or NotSupportedException) { rows = null; }
        return new ModelReportCache(file, source, game, rows);
    }

    static string KeyOf(ModelEntry e) => e.RomfsPath;

    /// The kept result for <paramref name="e"/> when the file is unchanged since; null when it has to be read.
    public ModelReport? Get(ModelEntry e)
    {
        if (!_rows.TryGetValue(KeyOf(e), out var r) || r.Size != e.StoredSize || r.Ticks != e.ModifiedTicks) return null;
        return new ModelReport
        {
            Entry = e, FromCache = true, State = r.State, VanillaRestbl = r.Vanilla, RequiredRestbl = r.Required,
            DictionaryId = r.Dictionary, PlainSize = r.Plain, Error = r.Error,
        };
    }

    /// Keeps a result just worked out.
    public void Put(ModelReport r)
    {
        var e = r.Entry;
        _rows[KeyOf(e)] = new Row(e.StoredSize, e.ModifiedTicks, r.State, r.VanillaRestbl, r.RequiredRestbl, r.DictionaryId, r.PlainSize, r.Error);
        Interlocked.Increment(ref _changes);
    }

    /// Forgets the files the source no longer has.
    public void KeepOnly(IEnumerable<ModelEntry> entries)
    {
        var keep = entries.Select(KeyOf).ToHashSet(StringComparer.Ordinal);
        foreach (var k in _rows.Keys) if (!keep.Contains(k) && _rows.TryRemove(k, out _)) Interlocked.Increment(ref _changes);
    }

    /// Writes the results when any changed (beside the file, then moved over it: a crash never leaves half of it).
    public void Save()
    {
        if (Interlocked.Exchange(ref _changes, 0) == 0) return;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(File)!);
            string tmp = File + ".tmp";
            using (var fs = System.IO.File.Create(tmp))
                JsonSerializer.Serialize(fs, new Stored(Schema, Source, Game, new Dictionary<string, Row>(_rows, StringComparer.Ordinal)), Json);
            System.IO.File.Move(tmp, File, overwrite: true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }   // kept in memory; read again next time
    }
}
