using System.Text.Json;
using OotModStudio.Workspace;

namespace OotModStudio.Import.Swap;

/// The local ranges a hair cloth had before <see cref="HairOverEquipment"/> widened them, kept in the mod so a later
/// fit (the equipment moved in the Position panel, another shield, the fit made again) counts from the character's
/// own ranges and not from widened ones: moving the equipment back gives the earlier bytes, and switching the fit off
/// can put the ranges back.
///
/// Stored in &lt;mod&gt;/.hair-over-equipment.json (beside .equipment-offsets.json; outside romfs, so it is never
/// installed): <c>{ "format": 1, "cloth": { romfs path: { mesh: [metres, ...] } }, "fromSwap": [romfs path, ...] }</c>,
/// one number per local range constraint in the file's order. Numbers are the file's own 32-bit values written
/// exactly. "fromSwap" (left out when empty) names the cloth files that are a swap's own copy of the character's
/// cloth (<see cref="FromSwap(string?, string)"/>).
///
/// Read and written through <see cref="LibraryFile"/> (review 2026-11-26, D1 / B4): this store keeps only the schema.
/// A file that is there but can't be read (locked, bad JSON) is Unreadable, never "nothing kept": <see cref="Check"/>
/// and the <c>out problem</c> forms say so, and <see cref="Save"/> / <see cref="Forget"/> are refused
/// (<see cref="LibraryFileUnreadableException"/>, an IOException; nothing written, a set-aside copy
/// ".hair-over-equipment.json.unreadable" kept when the bytes could be read).
public static class HairFitStore
{
    public const string FileName = ".hair-over-equipment.json";

    public static string PathFor(string modRoot) => Path.Combine(modRoot, FileName);

    static readonly JsonSerializerOptions Json = new() { WriteIndented = true };

    /// What the file holds: per cloth file its meshes' own ranges, and the cloth files that are a swap's own copy.
    sealed class Kept
    {
        public Dictionary<string, Dictionary<string, float[]>> Cloth { get; } = new(StringComparer.OrdinalIgnoreCase);
        public HashSet<string> FromSwap { get; } = new(StringComparer.OrdinalIgnoreCase);
    }

    /// The schema: throws (JsonException, InvalidDataException, InvalidOperationException) for a file it can't make
    /// sense of, which <see cref="LibraryFile"/> reads as Unreadable.
    static Kept Parse(string text)
    {
        var res = new Kept();
        using var doc = JsonDocument.Parse(text);
        if (doc.RootElement.ValueKind != JsonValueKind.Object) throw new InvalidDataException("the file isn't a JSON object");
        if (!doc.RootElement.TryGetProperty("cloth", out var cloth)) return res;
        if (cloth.ValueKind != JsonValueKind.Object) throw new InvalidDataException("\"cloth\" isn't an object");
        foreach (var c in cloth.EnumerateObject())
        {
            if (c.Value.ValueKind != JsonValueKind.Object) continue;
            var meshes = new Dictionary<string, float[]>(StringComparer.Ordinal);
            foreach (var m in c.Value.EnumerateObject())
                if (m.Value.ValueKind == JsonValueKind.Array) meshes[m.Name] = m.Value.EnumerateArray().Select(x => (float)x.GetDouble()).ToArray();
            res.Cloth[c.Name] = meshes;
        }
        if (doc.RootElement.TryGetProperty("fromSwap", out var fs) && fs.ValueKind == JsonValueKind.Array)
            foreach (var x in fs.EnumerateArray()) if (x.ValueKind == JsonValueKind.String && res.Cloth.ContainsKey(x.GetString()!)) res.FromSwap.Add(x.GetString()!);
        return res;
    }

    static string Serialize(Kept all)
    {
        var doc = new Dictionary<string, object>
        {
            ["format"] = 1,
            ["cloth"] = all.Cloth.OrderBy(kv => kv.Key, StringComparer.Ordinal).ToDictionary(kv => kv.Key, kv => (object)kv.Value.OrderBy(m => m.Key, StringComparer.Ordinal).ToDictionary(m => m.Key, m => m.Value.Select(x => (double)x).ToArray())),
        };
        if (all.FromSwap.Count > 0) doc["fromSwap"] = all.FromSwap.Order(StringComparer.Ordinal).ToArray();
        return JsonSerializer.Serialize(doc, Json);
    }

    static LibraryRead<Kept> Read(string? modRoot) =>
        LibraryFile.Read(string.IsNullOrWhiteSpace(modRoot) ? null : PathFor(modRoot), Parse, k => k.Cloth.Count == 0);

    /// Writes what is kept (none left: the file is taken away). Refused when <paramref name="read"/> was Unreadable.
    static void Write(LibraryRead read, Kept all)
    {
        if (all.Cloth.Count == 0) LibraryFile.Delete(read);
        else LibraryFile.Save(read, Serialize(all));
    }

    /// How the mod's file read: Missing (nothing kept), Found, or Unreadable (what it holds isn't known; its
    /// <see cref="LibraryRead.Problem"/> says why in a sentence for the user, and a save would be refused).
    public static LibraryRead Check(string? modRoot) => Read(modRoot);

    /// The own ranges kept for a cloth file of the mod (by mesh), or null when none are kept or the file couldn't be
    /// read (use the <c>out problem</c> form to tell the two apart).
    public static Dictionary<string, float[]>? Load(string? modRoot, string clothPath) => Load(modRoot, clothPath, out _);

    /// <see cref="Load(string?, string)"/>, with <paramref name="problem"/> set (a sentence for the user) when the file
    /// is there but couldn't be read: then null means "not known", not "nothing kept".
    public static Dictionary<string, float[]>? Load(string? modRoot, string clothPath, out string? problem)
    {
        var read = Read(modRoot);
        problem = read.Problem;
        return read.Found ? read.Value!.Cloth.GetValueOrDefault(clothPath.Replace('\\', '/')) : null;
    }

    /// Whether a cloth file of the mod is a swap's own copy of the character's cloth (kept by the swap that made it:
    /// the Position panel's save then makes it again from the swap, which always gives the same bytes): true or
    /// false when the file's ranges are kept, null when nothing is kept for it (or the file couldn't be read: see the
    /// <c>out problem</c> form).
    public static bool? FromSwap(string? modRoot, string clothPath) => FromSwap(modRoot, clothPath, out _);

    /// <see cref="FromSwap(string?, string)"/>, with <paramref name="problem"/> set when the file couldn't be read.
    public static bool? FromSwap(string? modRoot, string clothPath, out string? problem)
    {
        var read = Read(modRoot);
        problem = read.Problem;
        if (!read.Found) return null;
        clothPath = clothPath.Replace('\\', '/');
        return read.Value!.Cloth.ContainsKey(clothPath) ? read.Value.FromSwap.Contains(clothPath) : null;
    }

    /// Keeps the own ranges of a cloth file's meshes (a mesh kept before takes the ranges given now: a fit hands back
    /// the ranges it was given, and a cloth made again brings its own). <paramref name="fromSwap"/>: true when a swap
    /// made the cloth from the character's (meshes kept before that it doesn't name are dropped: the file is new),
    /// false when it is no longer one, null to leave that as it is. Nothing is written when nothing is new.
    /// Throws <see cref="LibraryFileUnreadableException"/> (an IOException, nothing written) when the file is there
    /// but couldn't be read: the other cloth files' ranges in it would be lost.
    public static void Save(string modRoot, string clothPath, IReadOnlyDictionary<string, float[]> own, bool? fromSwap = null)
    {
        if (own.Count == 0) return;
        clothPath = clothPath.Replace('\\', '/');
        var read = Read(modRoot);
        if (read.Unreadable) throw new LibraryFileUnreadableException(read);
        var all = read.ValueOr(new Kept());
        bool changed = false;
        if (!all.Cloth.TryGetValue(clothPath, out var meshes) || (fromSwap == true && meshes.Keys.Any(k => !own.ContainsKey(k)))) { all.Cloth[clothPath] = meshes = new Dictionary<string, float[]>(StringComparer.Ordinal); changed = true; }
        foreach (var (mesh, ranges) in own)
            if (!meshes.TryGetValue(mesh, out var have) || !have.AsSpan().SequenceEqual(ranges)) { meshes[mesh] = ranges; changed = true; }
        if (fromSwap is { } fs && all.FromSwap.Contains(clothPath) != fs) { if (fs) all.FromSwap.Add(clothPath); else all.FromSwap.Remove(clothPath); changed = true; }
        if (changed) Write(read, all);
    }

    /// <see cref="Save"/> without the throw: false, and why in a sentence, when it was refused or couldn't be written.
    public static bool TrySave(string modRoot, string clothPath, IReadOnlyDictionary<string, float[]> own, out string? problem, bool? fromSwap = null)
    {
        try { Save(modRoot, clothPath, own, fromSwap); problem = null; return true; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { problem = e.Message; return false; }
    }

    /// Forgets a cloth file's kept ranges (the file was made again from the character's own and nothing was fitted).
    /// Refused like <see cref="Save"/> when the file couldn't be read.
    public static void Forget(string modRoot, string clothPath)
    {
        var read = Read(modRoot);
        if (read.Unreadable) throw new LibraryFileUnreadableException(read);
        if (!read.Found) return;
        var all = read.Value!;
        clothPath = clothPath.Replace('\\', '/');
        if (!all.Cloth.Remove(clothPath)) return;
        all.FromSwap.Remove(clothPath);
        Write(read, all);
    }
}
