using System.Text.Json;
using OotModStudio.Workspace;

namespace OotModStudio.Gui;

/// What is known about clips that stretch a model: the worst bone stretch of each clip on each model it was
/// checked on, kept between sessions. Keys are "model|set path|clip", where the model is the one the clip plays
/// on, or "played-on&lt;-made-for" when it is retargeted from another character.
/// Saving happens on a background thread, only when something changed, and never twice at once.
public sealed class ClipHealthStore
{
    readonly Dictionary<string, float> _values;
    readonly object _lock = new();
    bool _dirty, _saving;

    public static string DefaultPath => System.IO.Path.Combine(AppPaths.Roaming, "cliphealth.json");

    /// Where the cache is kept (settable: tests and screenshot runs point it at a temp file).
    public string Path { get; set; }

    public ClipHealthStore(string path)
    {
        Path = path;
        try { _values = JsonSerializer.Deserialize<Dictionary<string, float>>(File.ReadAllText(path)) ?? []; }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException) { _values = []; }
    }

    /// The model part of a key: clips on their own character are keyed by it alone.
    public static string ModelKey(string playedOn, string? madeFor) => madeFor == null || madeFor == playedOn ? playedOn : $"{playedOn}<-{madeFor}";
    public static string Key(string modelKey, string setPath, string clip) => $"{modelKey}|{setPath}|{clip}";

    public int Count { get { lock (_lock) return _values.Count; } }

    /// Stretch of a clip on a model; -1 while it hasn't been checked.
    public float Get(string modelKey, string setPath, string clip)
    {
        lock (_lock) return _values.TryGetValue(Key(modelKey, setPath, clip), out var d) ? d : -1;
    }

    public bool Has(string modelKey, string setPath, string clip) { lock (_lock) return _values.ContainsKey(Key(modelKey, setPath, clip)); }

    public void Set(string modelKey, string setPath, string clip, float stretch)
    {
        lock (_lock)
        {
            string k = Key(modelKey, setPath, clip);
            if (_values.TryGetValue(k, out var old) && old == stretch) return;
            _values[k] = stretch; _dirty = true;
        }
    }

    /// Writes the cache in the background when it changed since the last save. Returns the save (already
    /// finished when there was nothing to write).
    public Task SaveSoon()
    {
        lock (_lock)
        {
            if (!_dirty || _saving) return Task.CompletedTask;
            _saving = true;
        }
        return Task.Run(() =>
        {
            try
            {
                while (true)
                {
                    string json, path;
                    lock (_lock) { if (!_dirty) return; _dirty = false; json = JsonSerializer.Serialize(_values); path = Path; }
                    try
                    {
                        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(path)!);
                        string tmp = path + ".writing";
                        File.WriteAllText(tmp, json);
                        File.Move(tmp, path, overwrite: true);
                    }
                    catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return; }   // a cache: the next scan fills it again
                }
            }
            finally { lock (_lock) _saving = false; }
        });
    }
}
