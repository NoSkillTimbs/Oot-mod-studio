using OotModStudio.Dialogue;

namespace OotModStudio.Schedule;

/// A source of the lines the Talk list shows and edits (D4): the ordinary dialogue of the message files
/// (<see cref="TextLineSource"/>) and the lines a character says at a place (<see cref="PlaceLineSource"/>). The list
/// asks the source a line belongs to; it keeps no state of its own about either kind. The rows it draws are
/// <see cref="DialogueLine"/>s (the list's row type), made by the source that owns them.
public interface ITalkLineSource
{
    /// The line is one of this source's.
    bool Owns(DialogueLine line);
    /// Sets the line's text as typed. Null when it took; else why not (nothing changed: the markup isn't valid yet).
    string? Edit(DialogueLine line, string markup);
}

/// The ordinary dialogue: the Talk page's text (<see cref="DialogueSession"/>). Every edit is an entry of the tab's
/// pending changes (<see cref="PendingChanges.RecordText"/>; the keystrokes of one line are one entry).
public sealed class TextLineSource(DialogueSession session, Func<PendingChanges?> pending) : ITalkLineSource
{
    public bool Owns(DialogueLine line) => session.Store is { } s && ReferenceEquals(s.Find(line.File, line.Label), line);

    public string? Edit(DialogueLine line, string markup)
    {
        var before = line.Bytes;
        if (session.Edit(line, markup) is { } why) return why;
        if (!before.AsSpan().SequenceEqual(line.Bytes)) pending()?.RecordText(line.File, line.Label, before, line.Bytes);
        return null;
    }

    /// A line added (New line…): an entry whose undo takes it away again.
    public void Added(DialogueLine line) => pending()?.RecordText(line.File, line.Label, null, line.Bytes, coalesce: false);

    /// "Take out of the text layer" on a saved line: staged as a pending entry like any text edit (one Undo puts the
    /// line back as the layer has it; Save text takes it out of the layer). Null when it took; else why not.
    public string? TakeOutOfLayer(DialogueLine line)
    {
        var before = line.Bytes;
        if (session.StageUnlayer(line) is { } why) return why;
        pending()?.RecordText(line.File, line.Label, before, line.TakeOut ? null : line.Bytes, coalesce: false, description: $"Text: {line.Label} taken out of your text layer");
        return null;
    }

    /// A line's edit taken back (Revert line): an entry, so an undo puts the edit back.
    public void Reverted(string file, string label, byte[] before, byte[]? now) => pending()?.RecordText(file, label, before, now, coalesce: false, description: $"Text: {label} reverted");
}

/// <see cref="ITextLines"/> over the Talk page's text (the store "Text from" loaded): the port the pending changes
/// undo and redo text edits through.
public sealed class DialogueTextLines(DialogueSession session) : ITextLines
{
    public string? Language => session.Store?.Language;
    public string? Source => session.Store == null ? null : session.LoadedMod;
    public byte[]? Bytes(string file, string label) => session.Store?.Find(file, label)?.Bytes;
    public bool IsEdited(string file, string label) => session.Store?.Find(file, label)?.Edited == true;
    public IReadOnlyList<(string File, string Label)> Edited => session.Store?.Edited.Select(l => (l.File, l.Label)).ToList() ?? [];

    public string? Put(string file, string label, byte[]? bytes)
    {
        if (session.Store is not { } store) return "No text is loaded.";
        var line = store.Find(file, label);
        if (bytes == null)
        {
            if (line == null) return null;
            // a line only the text layer has: marked to come out of it at Save text (a redo of "Take out of the text layer")
            if (line is { Layered: true, Beneath: null, Added: false }) { store.MarkTakeOut(line); return null; }
            if (!line.Added) return $"{label} is a line of the file; only an added line can be taken away.";
            store.Revert(line);
            return null;
        }
        if (line == null)
        {
            try { store.Add(file, label, MsbtMarkup.ToMarkup(bytes)); }
            catch (Exception e) when (e is ArgumentException or FormatException) { return e.Message; }
            return null;
        }
        store.SetBytes(line, bytes);
        return null;
    }
}

/// The lines characters say at places (D4), as a line source of the Talk list: one section per place (the places a
/// character was moved to and those with lines of its own, from <see cref="NpcDay.PlaceSections"/>), its lines as
/// rows. An edit goes into the schedule session at once (<see cref="ScheduleSession.TypePlaceLine"/>: the keystrokes
/// of one line are one step and one pending entry, amended as the user types), so there is no timer and nothing to
/// flush: a character change or a save right after a keystroke already has it (E1, E2). Places are known by key
/// ("~place:scene#hash") and resolved among everyone's placements, never by the character shown.
public sealed class PlaceLineSource(ScheduleSession session, Func<string, IReadOnlyList<PlaceText>> placesOf) : ITalkLineSource
{
    /// The row of each line, by place key and label: the same object while the line is there, so the line being
    /// edited stays the selected row when the sections are listed again.
    readonly Dictionary<string, DialogueLine> _lines = new(StringComparer.Ordinal);
    readonly Dictionary<DialogueLine, (string Key, int Index)> _of = new(ReferenceEqualityComparer.Instance);
    readonly Dictionary<string, string> _titles = new(StringComparer.Ordinal);

    /// The place sections of a character, their lines as the session has them now.
    public IReadOnlyList<PlaceGroup> Groups(string actor)
    {
        _of.Clear();
        var res = new List<PlaceGroup>();
        foreach (var p in placesOf(actor))
        {
            _titles[p.Key] = p.Title;
            var lines = new List<DialogueLine>();
            for (int i = 0; i < p.Texts.Count; i++)
            {
                string label = i < p.Labels.Count ? p.Labels[i] : $"New_{i + 1}";
                string k = p.Key + "#" + label;
                byte[] bytes;
                try { bytes = MsbtMarkup.FromMarkup(p.Texts[i]); } catch (FormatException) { bytes = System.Text.Encoding.Unicode.GetBytes(p.Texts[i]); }
                // order past every line of the message file: the rows sort after them
                if (!_lines.TryGetValue(k, out var line)) _lines[k] = line = new DialogueLine(p.File, label, bytes, p.Unsaved ? null : bytes, 1_000_000 + i);
                else
                {
                    if (!line.Bytes.AsSpan().SequenceEqual(bytes)) line.Bytes = bytes;
                    line.Original = p.Unsaved ? null : bytes;
                }
                _of[line] = (p.Key, i);
                lines.Add(line);
            }
            res.Add(new PlaceGroup(p.Key, p.Title, lines, p.Tip, p.Detail));
        }
        return res;
    }

    /// The places of a character, for New line…'s "Where is it said?".
    public IReadOnlyList<(string Key, string Title)> Places(string actor) => placesOf(actor).Select(p => (p.Key, p.Title)).ToList();

    public bool Owns(DialogueLine line) => _of.ContainsKey(line);

    /// The place a line is said at: its key, its place among the place's lines, the section's title.
    public (string Key, int Index, string Title)? Where(DialogueLine line) =>
        _of.TryGetValue(line, out var at) ? (at.Key, at.Index, _titles.GetValueOrDefault(at.Key) ?? "this place") : null;

    public string Title(string key) => _titles.GetValueOrDefault(key) ?? "the place";

    /// The row of a place's line by its place among the place's lines (after <see cref="Groups"/>).
    public DialogueLine? LineAt(string key, int index) => _of.FirstOrDefault(kv => kv.Value.Key == key && kv.Value.Index == index).Key;

    public string? Edit(DialogueLine line, string markup)
    {
        if (!_of.TryGetValue(line, out var at)) return "That line is no longer listed at its place.";
        var o = session.TypePlaceLine(at.Key, at.Index, markup);
        if (!o.Ok) return o.Result.Errors.FirstOrDefault() ?? o.Label;
        try { line.Bytes = MsbtMarkup.FromMarkup(markup); } catch (FormatException) { }
        return null;
    }

    /// Adds a line at the end of a place's lines ("New line", to type over). Returns its place among the place's
    /// lines, or why it was refused.
    public (int Index, string? Why) Add(string key)
    {
        var texts = session.PlaceLinesAtKey(key).ToList();
        if (session.PlaceLinesAreUsualAtKey(key)) texts.Clear();   // the usual lines a move copied there: lines of the user's own replace them
        texts.Add("New line");
        var o = session.SetPlaceLinesAtKey(key, texts);
        return o is { Ok: false } ? (-1, o.Result.Errors.FirstOrDefault() ?? o.Label) : (texts.Count - 1, null);
    }

    /// Takes a line away from its place (the last one: the place has no lines of its own any more).
    public string? Remove(DialogueLine line)
    {
        if (!_of.TryGetValue(line, out var at)) return "That line is no longer listed at its place.";
        var texts = session.PlaceLinesAtKey(at.Key).ToList();
        if (at.Index < texts.Count) texts.RemoveAt(at.Index);
        var o = session.SetPlaceLinesAtKey(at.Key, texts);
        return o is { Ok: false } ? o.Result.Errors.FirstOrDefault() ?? o.Label : null;
    }
}
