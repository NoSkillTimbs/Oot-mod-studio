using OotModStudio.Containers;
using OotModStudio.Restbl;

namespace OotModStudio.Dialogue;

/// Moving text edits that live in a mod into the text layer (1.5.3 migration): before the layer, the Talk tab wrote its
/// edits into a mod (the user's "Ruto" mod held only Mals\USen). The user starts this for one mod; it finds the lines
/// that mod's message archives change from the game's and puts them into the layer. The mod itself is never changed.
///
/// Only the mod's own edits are moved (TXT-B3). Two kinds of changed line stay with the mod, because the layer
/// outranks everything and they are not the user's text:
/// - the lines its player swap's text pass wrote (<see cref="SwapTextRecord.Wrote"/>, origin "dialogue swap"): they
///   follow the player, so swapping again or swapping Link back must still be able to change them;
/// - the name plates (ActorMsg/Npc.msbt "…_Name", <see cref="SwapNames"/>): they follow the model the mod shows.
/// Both are counted and named in the question, not moved.
public static class TextLayerImport
{
    /// One line the mod changes (Added: the game has no such label).
    public sealed record Line(string Language, string File, string Label, byte[] Bytes, bool Added);

    /// What a mod's text has. Lines: the mod's own edits, which are moved; Archives: the message archives it ships;
    /// Kept: its other files that go with text (event flows, event rows: lines at a place), which are not moved and
    /// stay in the mod.
    public sealed record Found(string ModRoot, IReadOnlyList<Line> Lines, IReadOnlyList<string> Archives, IReadOnlyList<string> Kept)
    {
        public int Changed => Lines.Count(l => !l.Added);
        public int Added => Lines.Count(l => l.Added);

        /// The lines the mod's player swap wrote (the dialogue swap's): not moved, they stay the swap's.
        public IReadOnlyList<Line> SwapLines { get; init; } = [];
        /// The name plates the mod changes (ActorMsg/Npc.msbt "…_Name"): not moved, they stay with the mod's models.
        public IReadOnlyList<Line> NamePlates { get; init; } = [];

        /// "Ruto changes 3 lines of the game's text and adds 1 new line (Mals/USen.Product.110.sarc.zs)."
        public string Describe(string name)
        {
            string text = $"{name} changes {Changed} line{(Changed == 1 ? "" : "s")} of the game's text" +
                          (Added > 0 ? $" and adds {Added} new line{(Added == 1 ? "" : "s")}" : "") +
                          $" ({string.Join(", ", Archives)}).";
            if (SwapLines.Count > 0)
                text += $" Its player swap wrote {SwapLines.Count} more line{(SwapLines.Count == 1 ? "" : "s")} (the player's name and pronouns): " +
                        $"{(SwapLines.Count == 1 ? "that one stays" : "those stay")} with the swap and {(SwapLines.Count == 1 ? "is" : "are")} not moved, so swapping again can still change {(SwapLines.Count == 1 ? "it" : "them")}.";
            if (NamePlates.Count > 0)
                text += $" {NamePlates.Count} name plate{(NamePlates.Count == 1 ? "" : "s")} ({string.Join(", ", NamePlates.Select(l => l.Label).Distinct(StringComparer.Ordinal).Take(3))}{(NamePlates.Select(l => l.Label).Distinct(StringComparer.Ordinal).Count() > 3 ? ", …" : "")}) " +
                        $"{(NamePlates.Count == 1 ? "stays" : "stay")} with the mod too: {(NamePlates.Count == 1 ? "it follows" : "they follow")} the character it shows.";
            if (Kept.Count > 0)
                text += $" It also has {Kept.Count} event flow or event row file{(Kept.Count == 1 ? "" : "s")} ({string.Join(", ", Kept.Take(3))}{(Kept.Count > 3 ? ", …" : "")}): " +
                        "those are not text and stay in the mod, which must stay on for them.";
            return text;
        }
    }

    /// A name plate: a character's "&lt;actor&gt;_Name" line in ActorMsg/Npc.msbt.
    public static bool IsNamePlate(string file, string label) =>
        DialogueStore.FileName(file).Equals(SwapNames.File, StringComparison.Ordinal) && label.EndsWith(SwapNames.Suffix, StringComparison.Ordinal);

    /// The lines the mod's message archives change from the game's, for every language it ships: its own edits
    /// (<see cref="Found.Lines"/>), and apart from them the lines its player swap wrote and its name plates. Reads
    /// only; slow (unpacks the mod's archives; the game's come from the kept copies,
    /// <see cref="DialogueStore.GameArchive(Studio, string)"/>): run it off the UI thread.
    public static Found Find(Studio studio, string modRoot)
    {
        _ = studio.Vanilla ?? throw new InvalidOperationException("The game dump is needed (set it in Settings).");
        var lines = new List<Line>();
        var swapLines = new List<Line>();
        var plates = new List<Line>();
        var archives = new List<string>();
        var record = SwapTextRecord.Read(modRoot);
        foreach (var (language, rel) in DialogueStore.Archives(studio))
        {
            if (DialogueStore.ModArchive(studio.Game, modRoot, rel) is not { } plain) continue;
            archives.Add(rel);
            var mine = GameSarc.Read(plain);
            var theirs = DialogueStore.GameMembers(studio, rel);
            foreach (var (member, data) in mine.OrderBy(kv => kv.Key, StringComparer.Ordinal))
            {
                if (!member.EndsWith(".msbt", StringComparison.OrdinalIgnoreCase)) continue;
                var game = theirs.GetValueOrDefault(member);
                if (game != null && game.AsSpan().SequenceEqual(data)) continue;
                if (game == null) continue;   // a message file the game lacks: the layer only changes the game's files
                MsbtFile m, g;
                try { m = MsbtFile.Parse(data); g = MsbtFile.Parse(game); }
                catch (Exception e) when (e is InvalidDataException or NotSupportedException or IndexOutOfRangeException or ArgumentException) { continue; }
                foreach (var e in m.Entries())
                {
                    var was = g.Get(e.Label);
                    if (was != null && was.AsSpan().SequenceEqual(e.Bytes)) continue;
                    var line = new Line(language, member, e.Label, e.Bytes, was == null);
                    if (record.Wrote(language, member, e.Label, e.Bytes)) swapLines.Add(line);
                    else if (IsNamePlate(member, e.Label)) plates.Add(line);
                    else lines.Add(line);
                }
            }
        }
        // the files that go with text but are not text: named, left in the mod
        var kept = new List<string>();
        string romfs = Path.Combine(modRoot, "romfs");
        foreach (var dir in new[] { Path.Combine(romfs, "Event", "EventFlow"), Path.Combine(romfs, "RSDB") })
            if (Directory.Exists(dir))
                kept.AddRange(Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories)
                    .Where(f => Path.GetFileName(f).Contains("EventFlow", StringComparison.OrdinalIgnoreCase) || f.Contains(Path.DirectorySeparatorChar + "EventFlow" + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase) || Path.GetFileName(f).StartsWith("EventSetting", StringComparison.OrdinalIgnoreCase) || Path.GetFileName(f).StartsWith("GameAnalyzedEventInfo", StringComparison.OrdinalIgnoreCase))
                    .Select(f => Path.GetRelativePath(romfs, f).Replace('\\', '/')).Order(StringComparer.Ordinal));
        return new Found(modRoot, lines, archives, kept) { SwapLines = swapLines, NamePlates = plates };
    }

    /// Puts what was found into the layer and saves it. A line the layer already has is the user's newer edit: it
    /// is kept, not replaced. The swap's lines and the name plates are never put in. Returns what it came to, in
    /// words. Refused (<see cref="Workspace.LibraryFileUnreadableException"/>, nothing changed) while the layer's
    /// file couldn't be read: a layer that wasn't read is never added to and saved over (TXT-B1).
    public static string Into(TextLayer layer, Found found, string name)
    {
        layer.EnsureCanSave();
        int moved = 0, kept = 0;
        foreach (var l in found.Lines)
        {
            if (layer.Find(l.Language, l.File, l.Label) != null) { kept++; continue; }
            layer.Set(l.Language, l.File, l.Label, l.Bytes, l.Added);
            moved++;
        }
        if (moved > 0) layer.Save();
        int stayed = found.SwapLines.Count + found.NamePlates.Count;
        return $"Moved {moved} line{(moved == 1 ? "" : "s")} of {name}'s text into your text layer" +
               (kept > 0 ? $" ({kept} you had already edited in the layer kept your text)" : "") +
               $". {name} is unchanged: switch it off if text was all it held" + (found.Kept.Count > 0 ? " (it also has event flows or rows, which need it on)." : ".") +
               (stayed > 0 ? $" {stayed} line{(stayed == 1 ? "" : "s")} its player swap or its name plates set {(stayed == 1 ? "was" : "were")} left with {name}, which must stay on for {(stayed == 1 ? "it" : "them")}." : "");
    }
}
