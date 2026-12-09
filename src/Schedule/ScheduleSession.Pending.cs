using OotModStudio.Scene;

namespace OotModStudio.Schedule;

/// A line a character says at a place, as the all-dialogue search reads it: whose, the place's key ("~place:scene#hash",
/// the Talk list's), the place in words ("Zora's Domain"), its message file and label, its place among the place's
/// lines, its text (markup).
public sealed record PlaceLineAt(string Actor, string Key, string Where, string File, string Label, int Index, string Markup);

/// The session's side of the tab's one list of pending changes (<see cref="PendingChanges"/>, D3) and of place lines
/// as a line source (<see cref="PlaceLineSource"/>, D4): the seam the list drives the history through, and the place
/// lines found by the key the Talk list knows them by.
public sealed partial class ScheduleSession
{
    PendingChanges? _pending;

    /// Every unsaved change of the Schedules tab as an entry, with one Save and one undo over all of them (D3).
    public PendingChanges Pending => _pending ??= new PendingChanges(this);

    // ------------------------------------------------------------------ the seam PendingChanges drives

    /// Whether a recorded step is still in the history (it leaves when what it was made on is read again).
    internal bool HasStep(long id) => _history.Has(id);
    internal long NextUndoId => _history.NextUndoId;
    internal long NextRedoId => _history.NextRedoId;
    /// Ends a typing run: the next keystroke is a step of its own.
    internal void SealHistory() => _history.Seal();
    internal void ClearRedo() => _history.ClearRedo();
    /// Tests: a schedule counts as written (what a write into a mod does to it), without a mod or a game dump.
    internal void MarkSavedForTests(CharacterSchedule s) { _history.MarkSaved(s); _baseline[s] = Tables.Of(s); }
    /// Says that the pending changes outside the history changed (an imported animation's binding added, undone or
    /// written): what <see cref="UnsavedCount"/> counts changed, so every listener of <see cref="Changed"/> hears it.
    internal void AnnouncePending(string label) => Announce(new SessionChange(ChangeReason.Edit, SessionParts.Pending, label, [], []));

    // ------------------------------------------------------------------ place lines by the Talk list's key

    /// The placement a Talk list key ("~place:scene#hash") names among everyone's placements as this session has
    /// them, and the schedule its lines go on: the character's own (never a quest-step one), whoever is shown now (E1).
    (CharacterSchedule Schedule, NpcPlaces.Placed Placement)? PlaceOfKey(string key, out string why)
    {
        why = "";
        // the index is read by now (the Talk list lists place sections only then): Get answers from it, no scan
        var p = Places.Get().NowWithAnimals.Values.SelectMany(l => l).FirstOrDefault(x => NpcDay.PlaceKey(x.Scene, x.Hash) == key);
        if (p == null) { why = "That place is gone (undone, or the character was moved away from it)."; return null; }
        var s = _all.FirstOrDefault(x => !x.InPack && x.Character == p.Actor);
        if (s == null) { why = "Choose the character's own schedule (not a quest-step one)."; return null; }
        return (s, p);
    }

    /// The lines said at the place a Talk list key names, now (staged, else as the mod has them); empty when it has
    /// none of its own.
    public IReadOnlyList<string> PlaceLinesAtKey(string key) =>
        PlaceOfKey(key, out _) is { } at ? PlaceLinesAt(at.Schedule, at.Placement.Id)?.Lines ?? [] : [];

    /// Whether the lines at the place a key names are the character's usual ones a move copied there, unedited
    /// (<see cref="PlaceLinesSpot.Usual"/>): the first line the user adds there replaces them.
    public bool PlaceLinesAreUsualAtKey(string key)
    {
        if (PlaceOfKey(key, out _) is not { } at) return false;
        try { StageLines(at.Schedule.Character); return SpotFor(_talks.Now(at.Schedule.Character), at.Placement)?.Usual == true; }
        catch { return false; }
    }

    /// Sets the lines said at the place a key names (none: the place has no lines of its own any more), as one undo
    /// step. Null when nothing was asked (no lines there, none given); else what the edit did or why it was refused.
    public EditOutcome? SetPlaceLinesAtKey(string key, IReadOnlyList<string> texts)
    {
        if (PlaceOfKey(key, out string why) is not { } at) return EditOutcome.Refused("Lines at a place", why);
        if (texts.Count == 0 && PlaceLinesAt(at.Schedule, at.Placement.Id) == null) return null;
        return texts.Count == 0 ? RemovePlaceLines(at.Schedule, at.Placement.Id) : SetPlaceLines(at.Schedule, at.Placement.Id, texts);
    }

    /// Every line said at a place, of every character with place lines (staged in this session, else as the mod
    /// chosen for edits has them), for the all-dialogue search. Reading does not stage anything. A spot whose
    /// placement is not found any more is left out (it can't be replaced through its place).
    public IReadOnlyList<PlaceLineAt> AllPlaceLines()
    {
        var res = new List<PlaceLineAt>();
        foreach (var actor in _all.Where(x => !x.InPack).Select(x => x.Character).Distinct(StringComparer.Ordinal).OrderBy(a => a, StringComparer.Ordinal))
        {
            List<PlaceLinesSpot> spots;
            try { spots = _talks.Base.ContainsKey(actor) ? _talks.Now(actor) : PlaceLines.ReadState(_studio, ModRoot, actor); }
            catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException or FormatException) { continue; }
            if (spots.Count == 0) continue;
            IReadOnlyList<NpcPlaces.Placed> placements;
            try { placements = PlacementsOf(actor); }
            catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException or InvalidOperationException) { continue; }
            foreach (var sp in spots)
            {
                var p = placements.FirstOrDefault(x => sp.Scene.Length > 0 && x.Scene == sp.Scene && x.Hash == sp.Hash) ?? placements.FirstOrDefault(x => x.InstanceName == sp.Instance);
                if (p == null) continue;
                for (int i = 0; i < sp.Lines.Count; i++)
                    res.Add(new PlaceLineAt(actor, NpcDay.PlaceKey(p.Scene, p.Hash), p.Where, PlaceLines.MessageFile(actor),
                        i < sp.LabelList.Count ? sp.LabelList[i] : $"New_{i + 1}", i, sp.Lines[i]));
            }
        }
        return res;
    }

    /// One more keystroke in a line said at a place (D4): its text goes into the staged lines at once, as one step
    /// per typing run (the run's keystrokes amend the step it started, so one undo takes the run back, and nothing
    /// waits on a timer: a character change or a save right after the keystroke has it, E1/E2). A line that is not
    /// there yet, or typing that empties it, goes through <see cref="SetPlaceLinesAtKey"/> (labels and hooks change).
    /// Refused while the markup isn't valid yet (nothing changed then).
    public EditOutcome TypePlaceLine(string key, int index, string markup)
    {
        if (PlaceOfKey(key, out string why) is not { } at) return EditOutcome.Refused("Lines at a place", why);
        var (s, p) = at;
        string label = $"{Character(s.Character)}: place line at {p.Where} changed";
        if (string.IsNullOrWhiteSpace(markup)) return EditOutcome.Refused(label, "Type what the character says there (an empty line is not kept; Revert line takes it away).");
        var norm = PlaceLines.Normalize([markup], out string? bad);
        if (bad != null) return EditOutcome.Refused(label, bad);
        List<PlaceLinesSpot> spots;
        try { StageLines(s.Character); spots = _talks.Now(s.Character); }
        catch (Exception e) { return EditOutcome.Refused(label, e.Message); }
        var spot = SpotFor(spots, p);
        if (spot == null || index < 0 || index >= spot.Lines.Count)
        {
            var texts = (spot?.Lines ?? []).ToList();
            if (index >= 0 && index < texts.Count) texts[index] = norm[0]; else texts.Add(norm[0]);
            return SetPlaceLinesAtKey(key, texts) ?? EditOutcome.Refused(label, "Nothing to change.");
        }
        if (spot.Lines[index] == norm[0]) return new EditOutcome(label, new EditResult());
        var lines = spot.Lines.ToList();
        lines[index] = norm[0];
        var now = spots.Select(x => ReferenceEquals(x, spot) ? x with { Lines = lines, Usual = false } : x).ToList();   // edited: the user's own now
        string run = $"type:{key}#{index}";
        bool continues = Pending.Typing == run;
        (EditOutcome Outcome, HistoryChange? Done) r;
        try
        {
            r = Run(label, [s], [_talks], () =>
            {
                var res = new EditResult();
                _talks.Doc[s.Character] = ToDoc(now.OrderBy(x => x.N));
                res.Done.Add($"{Character(s.Character)}'s line {spot.LabelList.ElementAtOrDefault(index) ?? (index + 1).ToString()} at {p.Where} changed (written with Save to the mod).");
                return res;
            }, _ => [], run);
        }
        catch (Exception e) when (e is InvalidOperationException or InvalidDataException or IOException or FormatException) { return EditOutcome.Refused(label, e.Message); }
        Pending.Typing = r.Done != null ? run : null;
        Announce(ChangeReason.Edit, r.Done, typing: continues);
        return r.Outcome;
    }
}
