using System.IO.Hashing;
using OotModStudio.Containers;
using OotModStudio.Dialogue;
using OotModStudio.Restbl;

namespace OotModStudio.Mods;

/// The text layer at install (1.5.3): the user's text edits are not a mod and have no switch. After the mods that are
/// on are merged, each message archive the layer changes is taken as the install would put it (the winning mod's
/// copy, the merged one, or the game's own when no mod has one), the layer's lines are put in, and the result is
/// installed from the studio's own merged folder (<see cref="MergedFolder"/>) in place of that copy. The layer wins
/// only the lines it changes; every other line keeps the mods' text. The install's record (Data hashes) and the usual
/// stale-file pass clean it up when the layer changes or empties.
public static partial class Deployer
{
    /// The note on a planned file that carries the text layer.
    public const string TextLayerNote = "your text edits";

    /// Puts the library's text layer on the plan (once). Without a game dump or game data it can't be put on: the
    /// plan says so in a warning, and nothing of the layer is installed.
    internal static void ApplyTextLayer(DeployPlan plan, string? libraryRoot)
    {
        if (plan.TextLayerApplied || string.IsNullOrWhiteSpace(libraryRoot)) return;
        plan.TextLayerApplied = true;
        var vanilla = plan.Vanilla;
        var game = plan.Game;
        string? version;
        try { version = TextLayer.GameOf(vanilla); }
        catch (Exception e) when (e is IOException or InvalidDataException) { version = null; }
        if (version == null)
        {
            if (TextLayer.StampOf(libraryRoot).Length > 0)
                plan.Warnings.Add("Your text layer was not installed: the game dump is needed to put it on top of the mods (Settings).");
            return;
        }
        var layer = TextLayer.Open(libraryRoot, version);
        // not read is not empty: said, and nothing of it is installed (the lines it holds are not known; TXT-B1)
        if (layer.Problem != null) { plan.Warnings.Add($"Your text layer was not installed. {layer.Problem}"); return; }
        // an entry that can't be used (bad base64 or markup) is left out and named; the others install (TXT-B7)
        if (layer.SkippedNote is { } skipped) plan.Warnings.Add(skipped);
        if (layer.IsEmpty) return;
        if (game == null)
        {
            plan.Warnings.Add($"Your text layer ({layer.Count} line{(layer.Count == 1 ? "" : "s")}) was not installed: the RESTBL Calculator data folder is needed to pack it (Settings).");
            return;
        }
        var archives = DialogueStore.ArchivesOf(vanilla!);
        foreach (var language in layer.Languages)
        {
            if (!archives.TryGetValue(language, out var rel))
            {
                plan.Warnings.Add($"Your text layer has {language} lines, but the game has no {language} text: they were not installed.");
                continue;
            }
            int i = plan.Files.FindIndex(f => f.RomfsPath.Equals(rel, StringComparison.OrdinalIgnoreCase));
            var under = i >= 0 ? plan.Files[i] : null;
            if (under != null) rel = under.RomfsPath;
            string baseId = under == null ? "game"
                : under.Source != null ? $"{under.Source}*{FileStamp(under.Source).Length}*{FileStamp(under.Source).Ticks}"
                : $"{under.DataHash:x}*{under.Data!.Length}";
            InstallCache.Made made;
            try
            {
                // the hash reads every line's bytes: inside the try, so a line that can't be read fails this
                // language's layer with a warning, never the whole install check (TXT-B7)
                string key = $"textlayer|{rel}|{baseId}|{layer.HashOf(language):x}|{InstallCache.IdOf(game)}|{DumpKey(vanilla!)}";
                if (!InstallCache.TryGet(key, out made))
                {
                    made = PutTextLayer(layer, language, rel, under, game, vanilla!);
                    InstallCache.Put(key, made);
                }
            }
            catch (Exception e) when (e is IOException or InvalidDataException or ArgumentException or FormatException or NotSupportedException or IndexOutOfRangeException or InvalidOperationException or UnauthorizedAccessException)
            {
                plan.Warnings.Add($"Your {language} text edits couldn't be put on {rel} ({e.Message}); they were not installed.");
                continue;
            }
            var applied = (TextLayer.Applied)made.Extra!;
            // a message file that couldn't take its lines is left as it was; the other files' lines install (TXT-B5)
            if (applied.Failed.Count > 0)
                plan.Warnings.Add($"{applied.FailedLines} of your {language} text layer line{(applied.FailedLines == 1 ? "" : "s")} {(applied.FailedLines == 1 ? "was" : "were")} not installed: {string.Join("; ", applied.Failed.Take(3))}{(applied.Failed.Count > 3 ? $"; … ({applied.Failed.Count - 3} more message files)" : "")}. Your other lines were.");
            if (applied.Lines == 0 && applied.Failed.Count + applied.Missing.Count > 0)
            {
                // nothing of the layer went on: the archive stays as the plan had it
                if (applied.Missing.Count > 0)
                    plan.Warnings.Add($"Your text layer has {language} lines for {applied.Missing.Count} message file{(applied.Missing.Count == 1 ? "" : "s")} that {rel} doesn't have ({string.Join(", ", applied.Missing.Take(3))}{(applied.Missing.Count > 3 ? ", …" : "")}); those lines were not installed.");
                continue;
            }
            var file = new PlannedFile { RomfsPath = rel, Folder = MergedFolder, Data = made.Data, KnownHash = made.Hash, Note = TextLayerNote };
            if (i >= 0) plan.Files[i] = file; else plan.Files.Add(file);

            var names = under == null ? []
                : under.Folder == MergedFolder ? plan.Clashes.FirstOrDefault(c => c.RomfsPath.Equals(rel, StringComparison.OrdinalIgnoreCase))?.Mods.Select(m => m.Name).ToList() ?? []
                : plan.Enabled.Where(m => FolderName(m).Equals(under.Folder, StringComparison.OrdinalIgnoreCase)).Select(m => m.Name).ToList();
            string who = names.Count == 0 ? "the game's text" : string.Join(", ", names);
            string lines = $"{applied.Lines} line{(applied.Lines == 1 ? "" : "s")}";
            plan.Notes.Add($"Text layer: {lines} of your {language} text edits go on top of {who}" +
                           (applied.OverMods > 0 ? $"; {applied.OverMods} of them {(applied.OverMods == 1 ? "is a line" : "are lines")} {who} also change{(names.Count == 1 ? "s" : "")}, and your text is used there." : "."));
            if (applied.Missing.Count > 0)
                plan.Warnings.Add($"Your text layer has {language} lines for {applied.Missing.Count} message file{(applied.Missing.Count == 1 ? "" : "s")} that {rel} doesn't have ({string.Join(", ", applied.Missing.Take(3))}{(applied.Missing.Count > 3 ? ", …" : "")}); those lines were not installed.");
        }
    }

    /// One archive with the layer's lines of one language put in, packed the way the game reads it.
    static InstallCache.Made PutTextLayer(TextLayer layer, string language, string rel, PlannedFile? under, GameData game, VanillaStore vanilla)
    {
        // the game's own archive comes from the kept copy the Talk tab and the swap's text pass share (unpacked once
        // per game dump, DialogueStore.GameArchive), not read and unpacked here again
        byte[] plain;
        if (under == null)
        {
            if (!vanilla.Exists(rel)) throw new FileNotFoundException($"The game has no {rel}.");
            plain = DialogueStore.GameArchive(game, vanilla, rel).Plain;
        }
        else
        {
            var raw = under.Data ?? File.ReadAllBytes(under.Source!);
            plain = GameData.IsZstd(raw) ? game.Decompress(raw, rel) : raw;
        }
        // the game's own message files, asked for only when a mod's copy is under the layer (to tell the lines it changed)
        byte[]? GameMember(string member) =>
            vanilla.Exists(rel) ? DialogueStore.GameArchive(game, vanilla, rel).Members.GetValueOrDefault(member) : null;
        var outPlain = layer.ApplyToArchive(plain, language, under == null ? null : GameMember, out var applied);
        var packed = game.Compress(outPlain, rel);
        // packed with the game's own dictionary for the file, as the plan's other .zs files are
        uint want = (GameData.StoredWithoutDictionary(rel) ? 0u : VanillaDictionary(vanilla, rel)) ?? game.CompressDictionaryId(rel);
        if (GameData.IsZstd(packed) && GameData.FrameDictionaryId(packed) != want && game.RepackIfWrongDictionary(packed, rel, want) is { } repacked) packed = repacked;
        return new InstallCache.Made(packed, XxHash64.HashToUInt64(packed), applied);
    }
}
