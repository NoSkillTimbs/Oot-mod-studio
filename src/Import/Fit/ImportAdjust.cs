using System.Text.Json;
using System.Text.Json.Serialization;
using OotModStudio.Workspace;

namespace OotModStudio.Import.Fit;

/// The import's adjustments kept beside the mod (design B/G3, decision 10): &lt;mod&gt;/.import-adjust.json, read and
/// written through <see cref="LibraryFile"/> (atomic; an unreadable file is set aside, never written over).
/// Per model (its romfs path, as the import's record keys it):
///  * Steps: what the clip fix did on the last build (what, where, how much), shown in the list; each can be removed;
///  * Removed: the steps the user took away (the next build leaves them out);
///  * Approved: clips the user pressed Fix on (a fix that changes the look, applied from the next build on);
///  * Ignored: clips the user pressed Ignore on (no longer listed as a problem).
/// Every build replays the record: the automatic steps are made again the same way (same bytes for the same model),
/// minus the removed ones, plus the approved ones.
public static class ImportAdjust
{
    public const string FileName = ".import-adjust.json";

    public sealed class Step
    {
        /// "hide|G_Glove", "pull|G_Glove", "hand|G_Glove", "fix|Golden Gauntlets|Left forearm".
        public string Id { get; set; } = "";
        public string What { get; set; } = "";
        public string Where { get; set; } = "";
        public float Mm { get; set; }
        /// Faces hidden (LOD0) per shape, and vertices moved per shape.
        public Dictionary<string, int> Faces { get; set; } = [];
        public Dictionary<string, int> Vertices { get; set; } = [];
        public bool Automatic { get; set; } = true;
        [JsonIgnore] public string Sentence => $"{What}{(Where.Length > 0 ? ": " + Where : "")}{(Mm > 0 ? $" ({Mm:0.#} mm)" : "")}";
    }

    public sealed class Record
    {
        public List<Step> Steps { get; set; } = [];
        public List<string> Removed { get; set; } = [];
        public List<string> Approved { get; set; } = [];
        public List<string> Ignored { get; set; } = [];
        [JsonIgnore] public bool IsEmpty => Steps.Count == 0 && Removed.Count == 0 && Approved.Count == 0 && Ignored.Count == 0;
    }

    sealed class FileDoc
    {
        public int Version { get; set; } = 1;
        public SortedDictionary<string, Record> Models { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    }

    static readonly JsonSerializerOptions Json = new() { WriteIndented = true, PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

    public static string PathFor(string modRoot) => Path.Combine(modRoot, FileName);

    static LibraryRead<FileDoc> ReadDoc(string modRoot) =>
        LibraryFile.Read(PathFor(modRoot), t => string.IsNullOrWhiteSpace(t) ? new FileDoc() : JsonSerializer.Deserialize<FileDoc>(t, Json) ?? throw new JsonException("empty"), d => d.Models.Count == 0);

    /// The record for one model (empty when there is none). <paramref name="problem"/>: why the file couldn't be read.
    public static Record For(string modRoot, string model, out string? problem)
    {
        var r = ReadDoc(modRoot);
        problem = r.Unreadable ? r.Problem : null;
        var doc = r.ValueOr(new FileDoc());
        return doc.Models.TryGetValue(model, out var rec) ? rec : new Record();
    }

    public static Record For(string modRoot, string model) => For(modRoot, model, out _);

    /// Changes one model's record and saves (false and the problem when the file is unreadable or can't be written).
    public static bool Change(string modRoot, string model, Action<Record> change, out string? problem)
    {
        var r = ReadDoc(modRoot);
        if (r.Unreadable) { problem = r.Problem ?? "the file can't be read"; return false; }
        var doc = r.ValueOr(new FileDoc());
        if (!doc.Models.TryGetValue(model, out var rec)) doc.Models[model] = rec = new Record();
        change(rec);
        foreach (var k in doc.Models.Where(kv => kv.Value.IsEmpty).Select(kv => kv.Key).ToList()) doc.Models.Remove(k);
        if (doc.Models.Count == 0 && r.State == LibraryFileState.Missing) { problem = null; return true; }
        return LibraryFile.TrySave(r, JsonSerializer.Serialize(doc, Json), out problem);
    }

    /// Keeps the steps a build made (the user's choices stay as they are).
    public static bool SaveSteps(string modRoot, string model, IReadOnlyList<Step> steps, out string? problem) =>
        Change(modRoot, model, rec => rec.Steps = steps.ToList(), out problem);

    public static bool Ignore(string modRoot, string model, string clipId, out string? problem) =>
        Change(modRoot, model, rec => { if (!rec.Ignored.Contains(clipId)) rec.Ignored.Add(clipId); }, out problem);

    public static bool Approve(string modRoot, string model, string clipId, out string? problem) =>
        Change(modRoot, model, rec => { if (!rec.Approved.Contains(clipId)) rec.Approved.Add(clipId); rec.Ignored.Remove(clipId); }, out problem);

    public static bool RemoveStep(string modRoot, string model, string stepId, out string? problem) =>
        Change(modRoot, model, rec => { if (!rec.Removed.Contains(stepId)) rec.Removed.Add(stepId); rec.Steps.RemoveAll(s => s.Id == stepId); if (stepId.StartsWith("fix|", StringComparison.Ordinal)) rec.Approved.Remove(stepId[4..]); }, out problem);
}
