using System.Text.Json;
using System.Text.Json.Nodes;

namespace OotModStudio.Sound;

/// One take's stored choice. <paramref name="HasClip"/> false: the take plays the automatic match (only its lock is
/// stored); true: it plays <paramref name="Clip"/>, a full cue name of any voice bank (null = the original sound).
public sealed record VoiceTakeChoice(bool HasClip, string? Clip, bool Locked)
{
    /// Nothing to keep: the automatic match, unlocked.
    public bool IsEmpty => !HasClip && !Locked;
}

/// The swap voice editor's choices for one target bank: the source bank the automatic match used, its language, and the
/// takes that differ from that match (or are locked), by the target's own cue name.
public sealed class VoiceChoiceSet
{
    /// "NV_Dampe", "NV_USen_Custom_Saria".
    public string Source { get; init; } = "";
    public string Language { get; init; } = VoiceSwap.DefaultLanguage;
    public Dictionary<string, VoiceTakeChoice> Takes { get; init; } = new(StringComparer.Ordinal);
}

/// The swap voice editor's choices, kept in &lt;mod&gt;/.voice-choices.json (beside .imports.json; outside romfs, so never
/// installed), laid out like <see cref="Import.Swap.EquipmentOffsets"/>:
/// <code>
/// { "Player_Child": { "source": "NV_Dampe", "language": "USen",
///                     "takes": { "Vo_PlChild_SwordAttack_S_01": { "clip": "NV_Malon_Child_Angry01", "locked": true },
///                                "Vo_PlChild_Damage_B_02": { "clip": null } } } }
/// </code>
/// Keyed by target bank (Player_Child, Player_Adult, NV_&lt;Type&gt;): a mod holds one of each. A take without "clip" plays
/// the automatic match; "clip": null plays the original sound. Empty takes and targets are left out, and the file is
/// deleted when nothing is left. A bad file or entry reads as nothing.
public static class VoiceChoices
{
    public const string FileName = ".voice-choices.json";

    public static string PathFor(string modRoot) => Path.Combine(modRoot, FileName);

    static readonly JsonSerializerOptions Json = new() { WriteIndented = true };

    /// Every target's choices in the mod (none when the file is missing or unreadable).
    public static Dictionary<string, VoiceChoiceSet> LoadAll(string? modRoot)
    {
        var res = new Dictionary<string, VoiceChoiceSet>(StringComparer.Ordinal);
        if (string.IsNullOrWhiteSpace(modRoot) || !File.Exists(PathFor(modRoot))) return res;
        try
        {
            if (JsonNode.Parse(File.ReadAllText(PathFor(modRoot))) is not JsonObject root) return res;
            foreach (var (target, node) in root)
            {
                if (node is not JsonObject o) continue;
                var takes = new Dictionary<string, VoiceTakeChoice>(StringComparer.Ordinal);
                if (o["takes"] is JsonObject t)
                    foreach (var (cue, tn) in t)
                        if (ReadTake(tn) is { IsEmpty: false } c) takes[cue] = c;
                if (takes.Count == 0) continue;
                res[target] = new VoiceChoiceSet
                {
                    Source = Str(o["source"]) ?? "",
                    Language = Str(o["language"]) ?? VoiceSwap.DefaultLanguage,
                    Takes = takes,
                };
            }
        }
        catch (Exception e) when (e is JsonException or IOException or UnauthorizedAccessException or InvalidOperationException) { res.Clear(); }
        return res;
    }

    /// The target's choices in the mod; null when it has none.
    public static VoiceChoiceSet? Load(string? modRoot, string targetBank) => LoadAll(modRoot).GetValueOrDefault(targetBank);

    /// Replaces the target's choices in the mod (empty takes are left out; none at all, or null, removes the target, and
    /// the file when no target is left).
    public static void Save(string modRoot, string targetBank, VoiceChoiceSet? choices)
    {
        var all = LoadAll(modRoot);
        var mine = choices?.Takes.Where(kv => !kv.Value.IsEmpty).ToDictionary(kv => kv.Key, kv => kv.Value, StringComparer.Ordinal);
        if (choices != null && mine!.Count > 0)
            all[targetBank] = new VoiceChoiceSet { Source = choices.Source, Language = choices.Language, Takes = mine };
        else all.Remove(targetBank);
        string file = PathFor(modRoot);
        if (all.Count == 0) { if (File.Exists(file)) File.Delete(file); return; }

        var root = new JsonObject();
        foreach (var (target, set) in all.OrderBy(kv => kv.Key, StringComparer.Ordinal))
        {
            var takes = new JsonObject();
            foreach (var (cue, c) in set.Takes.OrderBy(kv => kv.Key, StringComparer.Ordinal))
            {
                var t = new JsonObject();
                if (c.HasClip) t["clip"] = c.Clip;          // null is written: the original sound
                if (c.Locked) t["locked"] = true;
                takes[cue] = t;
            }
            root[target] = new JsonObject { ["source"] = set.Source, ["language"] = set.Language, ["takes"] = takes };
        }
        Directory.CreateDirectory(modRoot);
        File.WriteAllText(file, root.ToJsonString(Json));
    }

    static VoiceTakeChoice? ReadTake(JsonNode? n)
    {
        if (n is not JsonObject o) return null;
        bool has = o.TryGetPropertyValue("clip", out var clipNode);
        string? clip = null;
        if (has && clipNode != null)
        {
            clip = Str(clipNode);
            if (string.IsNullOrWhiteSpace(clip)) return null;      // not a cue name
        }
        bool locked = false;
        if (o.TryGetPropertyValue("locked", out var ln) && ln != null)
        {
            if (ln is not JsonValue v || !v.TryGetValue(out locked)) return null;
        }
        return new VoiceTakeChoice(has, clip, locked);
    }

    static string? Str(JsonNode? n) => n is JsonValue v && v.TryGetValue(out string? s) ? s : null;
}
