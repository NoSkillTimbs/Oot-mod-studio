using System.Text.Json;

namespace OotModStudio.Import;

/// What was chosen in the import screen for a file's last build, so opening the same file again starts there. Kept per
/// file (its full path) in one small json file, the newest 100.
public sealed class ImportChoices
{
    const int Keep = 100;

    public DateTime When { get; set; }
    public int Triangles { get; set; }
    public bool KeepHead { get; set; }
    public bool KeepColours { get; set; }
    public bool PlayAsColours { get; set; }
    public bool N64Proportions { get; set; }
    public bool RealHeight { get; set; } = true;
    public bool Voice { get; set; } = true;
    /// Null: never set by the user (it follows the file).
    public bool? GameWeights { get; set; }
    public Dictionary<string, bool> Parts { get; set; } = [];
    /// Game bone → the file's bone picked for it.
    public Dictionary<string, string> Bones { get; set; } = [];

    static Dictionary<string, ImportChoices> Read(string store)
    {
        try
        {
            if (File.Exists(store) && JsonSerializer.Deserialize<Dictionary<string, ImportChoices>>(File.ReadAllText(store)) is { } d)
                return new(d, StringComparer.OrdinalIgnoreCase);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { }
        return new(StringComparer.OrdinalIgnoreCase);
    }

    public static ImportChoices? Load(string store, string file) => Read(store).GetValueOrDefault(Path.GetFullPath(file));

    /// Only a convenience: a store that can't be written is logged, never an error of the build.
    public static void Save(string store, string file, ImportChoices choices, Action<string>? log = null)
    {
        try
        {
            var all = Read(store);
            choices.When = DateTime.UtcNow;
            all[Path.GetFullPath(file)] = choices;
            foreach (var old in all.OrderByDescending(x => x.Value.When).Skip(Keep).Select(x => x.Key).ToList()) all.Remove(old);
            Directory.CreateDirectory(Path.GetDirectoryName(store)!);
            string tmp = store + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(all));
            File.Move(tmp, store, true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { log?.Invoke($"Couldn't remember the import settings: {ex.Message}"); }
    }
}
