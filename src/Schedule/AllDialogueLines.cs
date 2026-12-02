using OotModStudio.Dialogue;

namespace OotModStudio.Schedule;

/// Every line of the text "Text from" shows, as the search and replace page reads them (the dump-backed
/// <see cref="ISearchLines"/> for "all dialogue"): each with the character whose message file it is in and when it is
/// said there, in the Lines page's words (<see cref="LinesLayout"/>: Everyday, a mask, "Quest step: …", Nearby, the
/// sub-headers of Other, "Not spoken"); lines in no character's file (quest log, signs, menus) with no character
/// ("No speaker"). Name plates (the names above text boxes) are never listed. A line whose text comes from a mod says
/// which; one the player swap wrote (not edited since) says so.
/// The situations are worked out once per text and index (<see cref="SituationsOf"/>; a second or so for the whole
/// game, off the UI thread) and kept while the same text and index are shown.
/// The lines characters say at places (<paramref name="places"/>, from the schedule data: <see cref="ScheduleSession.AllPlaceLines"/>)
/// are read too, after the text: each with its character and "at &lt;place&gt;" as when it is said; a line of the text
/// with the same file and label (a place line saved into the mod shown) is read as the place line only.
public sealed class AllDialogueLines(DialogueStore store, DialogueIndex? index, string? source, IReadOnlyList<PlaceLineAt>? places = null) : ISearchLines
{
    public string Language => store.Language;
    public string? Source => source;

    /// The character (""): no speaker), the situation and its words, per line.
    public readonly record struct Situation(string Character, LineSituation Kind, string Detail);

    static readonly System.Runtime.CompilerServices.ConditionalWeakTable<DialogueStore, Tuple<DialogueIndex?, Dictionary<DialogueLine, Situation>>> Kept = new();

    /// When each line is said, for every character with a message file (kept per text and index).
    /// <paramref name="progress"/>: told (characters done, characters in all) as it works them out (not when kept).
    public static Dictionary<DialogueLine, Situation> SituationsOf(DialogueStore store, DialogueIndex? index, Action<int, int>? progress = null)
    {
        lock (Kept)
            if (Kept.TryGetValue(store, out var kept) && ReferenceEquals(kept.Item1, index)) return kept.Item2;
        var map = new Dictionary<DialogueLine, Situation>(ReferenceEqualityComparer.Instance);
        const string folder = "EventFlowMsg/";
        var characters = store.AllLines().Select(l => l.File).Distinct(StringComparer.Ordinal)
            .Where(f => f.StartsWith(folder, StringComparison.Ordinal)).Select(f => f[folder.Length..]).Select(n => n.EndsWith(".msbt", StringComparison.Ordinal) ? n[..^5] : n)
            .Where(n => !n.Contains('/'))
            .Distinct(StringComparer.Ordinal).OrderBy(c => c, StringComparer.Ordinal).ToList();
        int done = 0;
        foreach (var who in characters)
        {
            progress?.Invoke(done++, characters.Count);
            var scope = ConversationRows.InScope(store, index, who, all: false, truthOnly: false);
            var conversations = index?.ConversationsFor(who) ?? [];
            if (conversations.Count > 0)
            {
                var listing = LinesLayout.Build(scope, [], new Dictionary<DialogueLine, string>(), new HashSet<string>(), store, conversations, who, false, null, null);
                string section = "";
                string? sub = null;
                foreach (var r in listing.Rows)
                {
                    if (r.Header != null && r.Section) { section = r.Header; sub = null; continue; }
                    if (r.Header != null) { sub = r.Header; continue; }
                    if (r.Line is not { } l || map.ContainsKey(l)) continue;
                    var (kind, detail) = section switch
                    {
                        LinesLayout.Everyday => (LineSituation.Everyday, "Everyday"),
                        LinesLayout.Nearby => (LineSituation.Nearby, "Nearby"),
                        LinesLayout.Masks => (LineSituation.Mask, string.IsNullOrEmpty(r.When) ? "A mask" : r.When!),
                        _ when sub == ConversationRows.NotSpoken => (LineSituation.NotSpoken, "Not spoken"),
                        _ => (LineSituation.Group, sub ?? "Other"),
                    };
                    map[l] = new Situation(who, kind, detail);
                }
                foreach (var s in listing.Steps)
                    foreach (var l in s.Differ)
                        if (!map.ContainsKey(l)) map[l] = new Situation(who, LineSituation.QuestStep, "Quest step: " + s.Step.Name);
            }
            // the rest of its own file: nothing of it says them (a file named after an event, not a character: an event's lines)
            foreach (var l in scope)
                if (!map.ContainsKey(l))
                    map[l] = new Situation(who, conversations.Count > 0 ? LineSituation.NotSpoken : LineSituation.Other,
                        conversations.Count > 0 ? "Not spoken" : IsCharacter(who) ? "Its lines" : "Event");
        }
        progress?.Invoke(characters.Count, characters.Count);
        lock (Kept) { Kept.AddOrUpdate(store, Tuple.Create(index, map)); }
        return map;
    }

    /// How many lines <see cref="Lines"/> reads: the text's and the place lines.
    public int Count => store.AllLines().Count() + (places?.Count ?? 0);

    public IEnumerable<SearchLine> Lines()
    {
        var situations = SituationsOf(store, index);
        var atPlaces = (places ?? []).Select(p => (p.File, p.Label)).ToHashSet();
        foreach (var l in store.AllLines())
        {
            if (TextLayerImport.IsNamePlate(l.File, l.Label)) continue;      // the names above text boxes are never listed
            if (atPlaces.Contains((l.File, l.Label))) continue;              // a place line saved into the mod shown: read below, as the place line
            var s = situations.TryGetValue(l, out var at) ? at
                : PendingChanges.CharacterOfFile(l.File) is { Length: > 0 } who ? new Situation(who, LineSituation.Other, "Its lines")
                : new Situation("", LineSituation.Other, NoSpeakerDetail(l.File));
            string? mod = l.Origin is { Kind: TextContributor.Mod, Mod: { } m } ? m : null;
            bool bySwap = !l.Edited && l.Origin is { Kind: TextContributor.DialogueSwap };
            yield return new SearchLine(s.Character, s.Kind, l.File, l.Label, l.Markup, l.GameMarkup, Detail: s.Detail, FromMod: mod, BySwap: bySwap);
        }
        // the lines characters say at places (schedule data): replaced through the session, saved with "Save to <mod>"
        foreach (var p in places ?? [])
            yield return new SearchLine(p.Actor, LineSituation.PlaceLine, p.File, p.Label, p.Markup, null, p.Key, p.Index, Detail: "at " + p.Where);
    }

    /// A message file named after a character ("Npc_Kokiri_Saria_Child", "Animal_Dog_Richard_01"), not an event
    /// ("AwakeForest", "Dm_…").
    public static bool IsCharacter(string name) => name.StartsWith("Npc", StringComparison.Ordinal) || name.StartsWith("Animal_", StringComparison.Ordinal);

    /// What a line with no speaker is, from its message file: "ActorMsg/Npc" → "Npc", "StaticMsg/QuestLog" → "Quest Log".
    static string NoSpeakerDetail(string file)
    {
        string name = file[(file.LastIndexOf('/') + 1)..];
        if (name.EndsWith(".msbt", StringComparison.Ordinal)) name = name[..^5];
        return DialogueWords.Words(name);
    }
}

/// Markup as the search page shows it: the words only (tags left out, a line break a space), with each match's place
/// in those words.
public static class SearchDisplay
{
    /// The words of <paramref name="markup"/> and where <paramref name="ranges"/> (raw markup positions) are in them.
    public static (string Text, List<(int Start, int Length)> Marks) Of(string markup, IReadOnlyList<MatchRange> ranges)
    {
        var sb = new System.Text.StringBuilder(markup.Length);
        var marks = new List<(int, int)>();
        foreach (var t in MarkupTokens.Read(markup))
        {
            switch (t.Kind)
            {
                case MarkupPiece.Text:
                    int at = sb.Length;
                    string raw = markup.Substring(t.Start, t.Length);
                    sb.Append(raw.Replace("\r\n", " ").Replace('\n', ' ').Replace('\r', ' '));
                    foreach (var r in ranges)
                        if (r.Start >= t.Start && r.Start + r.Length <= t.Start + t.Length) marks.Add((at + r.Start - t.Start, r.Length));
                    break;
                case MarkupPiece.Brace: sb.Append(t.Text); break;
                default: if (t.IsPage) sb.Append(' '); break;
            }
        }
        return (sb.ToString(), marks);
    }
}
