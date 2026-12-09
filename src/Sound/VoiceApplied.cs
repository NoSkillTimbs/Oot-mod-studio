using System.Text.Json;
using System.Text.Json.Nodes;
using OotModStudio.Workspace;

namespace OotModStudio.Sound;

/// One target's voice swap as the mod has it: the bank written and, for each take, the clip it plays
/// ("Sound/Resource/NV_Dampe.bars.zs|NV_Dampe_Angry00").
public sealed record VoiceAppliedSet(string Bank, IReadOnlyDictionary<string, string> Takes);

/// What the last voice swap wrote into a mod, per target bank, in &lt;mod&gt;/.voice-applied.json (beside .imports.json and
/// .voice-choices.json; outside romfs, so never installed):
/// <code>
/// { "Player_Child": { "bank": "Sound/Resource/Player_Child.bars.zs",
///                     "takes": { "Vo_PlChild_SwordAttack_S_01": "Sound/Resource/NV_Dampe.bars.zs|NV_Dampe_Angry00" } } }
/// </code>
/// The voice choices (.voice-choices.json) say what the user picked; this says what is in the mod. The audio editor
/// reads it to put a voice take back when it lets go of a cue (<see cref="SoundBanks"/>), and switching the voice off
/// reads it to know which cues are the voice's. The file is deleted when no target is left.
/// Read and written through <see cref="LibraryFile"/> (review 2026-11-25, candidate 2): a file that can't be read
/// (locked, or not this JSON) is never taken for "no voice swap" by a writer. <see cref="Load"/> still shows it as
/// none; <see cref="Save"/> and the rebuilds (<see cref="ForWrite"/>) refuse, with a copy of the file set aside.
/// A voice rebuild that stops part way leaves <see cref="LibraryFile.MarkUnfinished"/>'s mark beside the file
/// (<see cref="Unfinished"/>, AUD-N2): the records then name every take that may be in the bank.
public static class VoiceApplied
{
    public const string FileName = ".voice-applied.json";

    public static string PathFor(string modRoot) => Path.Combine(modRoot, FileName);

    static readonly JsonSerializerOptions Json = new() { WriteIndented = true };

    /// The file as <see cref="LibraryFile"/> read it: Missing, Found (the targets) or Unreadable.
    public static LibraryRead<Dictionary<string, VoiceAppliedSet>> Read(string? modRoot) =>
        LibraryFile.Read(string.IsNullOrWhiteSpace(modRoot) ? null : PathFor(modRoot), Parse, v => v.Count == 0);

    static Dictionary<string, VoiceAppliedSet> Parse(string text)
    {
        var res = new Dictionary<string, VoiceAppliedSet>(StringComparer.Ordinal);
        if (string.IsNullOrWhiteSpace(text)) return res;
        if (JsonNode.Parse(text) is not JsonObject root) throw new InvalidDataException("it isn't a list of voice swaps");
        foreach (var (target, node) in root)
        {
            if (node is not JsonObject o || Str(o["bank"]) is not { Length: > 0 } bank) continue;
            var takes = new Dictionary<string, string>(StringComparer.Ordinal);
            if (o["takes"] is JsonObject t)
                foreach (var (cue, v) in t)
                    if (Str(v) is { Length: > 0 } from) takes[cue] = from;
            res[target] = new VoiceAppliedSet(bank, takes);
        }
        return res;
    }

    /// The targets, for showing and for scans that only read: a file that can't be read shows as none (a writer uses
    /// <see cref="ForWrite"/>).
    public static Dictionary<string, VoiceAppliedSet> Load(string? modRoot) =>
        Read(modRoot).ValueOr(new Dictionary<string, VoiceAppliedSet>(StringComparer.Ordinal));

    /// The targets, for a rebuild of the mod's banks: throws (<see cref="LibraryFileUnreadableException"/>, an
    /// IOException; nothing written) when the file is there but can't be read, instead of rebuilding as if the mod
    /// had no voice swap.
    public static Dictionary<string, VoiceAppliedSet> ForWrite(string? modRoot)
    {
        var read = Read(modRoot);
        if (read.Unreadable) throw new LibraryFileUnreadableException(read);
        return read.ValueOr(new Dictionary<string, VoiceAppliedSet>(StringComparer.Ordinal));
    }

    /// The last voice rebuild into the mod stopped part way (what it was doing; null: it finished, or there was none).
    public static string? Unfinished(string? modRoot) => string.IsNullOrWhiteSpace(modRoot) ? null : LibraryFile.Unfinished(PathFor(modRoot));

    /// The cues of <paramref name="target"/>'s last voice swap in the mod (none when it has none).
    public static IEnumerable<string> Cues(string? modRoot, string target) =>
        Load(modRoot).TryGetValue(target, out var s) ? s.Takes.Keys : [];

    /// Replaces <paramref name="target"/>'s entry (null takes, or none: removes it, and the file when nothing is left).
    /// Refused (<see cref="LibraryFileUnreadableException"/>) when the file is there but couldn't be read.
    public static void Save(string modRoot, string target, string? bank, IReadOnlyDictionary<string, string>? takes)
    {
        var read = Read(modRoot);
        if (read.Unreadable) throw new LibraryFileUnreadableException(read);
        var all = read.ValueOr(new Dictionary<string, VoiceAppliedSet>(StringComparer.Ordinal));
        if (bank != null && takes is { Count: > 0 }) all[target] = new VoiceAppliedSet(bank, takes);
        else all.Remove(target);
        if (all.Count == 0) { LibraryFile.Delete(read); return; }
        var root = new JsonObject();
        foreach (var (t, set) in all.OrderBy(kv => kv.Key, StringComparer.Ordinal))
        {
            var o = new JsonObject();
            foreach (var (cue, from) in set.Takes.OrderBy(kv => kv.Key, StringComparer.Ordinal)) o[cue] = from;
            root[t] = new JsonObject { ["bank"] = set.Bank, ["takes"] = o };
        }
        LibraryFile.Save(read, root.ToJsonString(Json));
    }

    static string? Str(JsonNode? n) => n is JsonValue v && v.TryGetValue(out string? s) ? s : null;
}
